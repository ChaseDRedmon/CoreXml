using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using CoreXml.Mtom;
using CoreXml.Serialization;
using Xunit;

namespace CoreXml.Http.Tests;

[XmlRoot("MtomHttpDoc", Namespace = "urn:corexml:http:mtom")]
public sealed class MtomHttpDoc
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("SmallNote", Namespace = "urn:corexml:http:mtom")]
    public byte[]? SmallNote { get; set; }

    [XmlElement("Payload", Namespace = "urn:corexml:http:mtom")]
    public byte[]? Payload { get; set; }

    [XmlElement("StreamedAttachment", Namespace = "urn:corexml:http:mtom")]
    public Stream? StreamedAttachment { get; set; }
}

[XmlRoot("UnregisteredMtomDoc", Namespace = "urn:corexml:http:mtom")]
public sealed class UnregisteredMtomDoc
{
    public string Name { get; set; } = string.Empty;
}

[XmlSerializable(typeof(MtomHttpDoc))]
public sealed partial class MtomHttpDocContext : XmlSerializerContext;

public sealed class MtomHttpExtensionsTests
{
    private static byte[] MakeBytes(int length, byte seed)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < data.Length; i++)
        {
            data[i] = unchecked((byte)((i * 37 + seed) & 0xFF));
        }
        return data;
    }

    private static MtomHttpDoc CreateSample(string id = "DOC-42", byte[]? streamed = null) => new()
    {
        Id = id,
        SmallNote = MakeBytes(32, 1),
        Payload = MakeBytes(2048, 2),
        StreamedAttachment = streamed is null ? null : new MemoryStream(streamed, writable: false)
    };

    private static byte[] ReadAllBytes(Stream? stream)
    {
        Assert.NotNull(stream);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    [Fact]
    public void MtomXmlContent_precomputes_matching_headers_and_clones_limits()
    {
        var limits = new XmlXopLimits
        {
            MaxParts = 16,
            MaxPartBytes = 1024 * 1024,
            MaxInMemoryPartBytes = 512
        };

        MtomHttpDoc sample = CreateSample();
        using MtomXmlContent content = MtomXmlContent.Create(
            sample,
            MtomHttpDocContext.Default,
            limits: limits,
            startInfo: "application/soap+xml",
            boundary: "custom-bound-01",
            startContentId: "<root-part@example.org>");

        limits.MaxParts = 1;
        limits.MaxInMemoryPartBytes = 1;

        Assert.Equal("custom-bound-01", content.Boundary);
        Assert.Equal("root-part@example.org", content.StartContentId);
        Assert.Equal("application/soap+xml", content.StartInfo);
        Assert.Same(sample, content.Value);
        Assert.Equal(typeof(MtomHttpDoc), content.ObjectType);
        Assert.Same(MtomHttpDocContext.Default, content.Context);
        Assert.Null(content.Options);

        XmlXopLimits? snapshot = content.Limits;
        Assert.NotNull(snapshot);
        Assert.Equal(16, snapshot.MaxParts);
        Assert.Equal(512, snapshot.MaxInMemoryPartBytes);

        // Mutating snapshot must not affect internal limits
        snapshot.MaxParts = 2;
        Assert.Equal(16, content.Limits!.MaxParts);

        Assert.True(content.IsMtomContent());
        MediaTypeHeaderValue? ct = content.Headers.ContentType;
        Assert.NotNull(ct);
        Assert.Equal("multipart/related", ct.MediaType);
        Assert.Contains(ct.Parameters, p => string.Equals(p.Name, "type", StringComparison.Ordinal) && string.Equals(p.Value, "\"application/xop+xml\"", StringComparison.Ordinal));
        Assert.Contains(ct.Parameters, p => string.Equals(p.Name, "boundary", StringComparison.Ordinal) && string.Equals(p.Value, "\"custom-bound-01\"", StringComparison.Ordinal));
        Assert.Contains(ct.Parameters, p => string.Equals(p.Name, "start", StringComparison.Ordinal) && string.Equals(p.Value, "\"<root-part@example.org>\"", StringComparison.Ordinal));
        Assert.Contains(ct.Parameters, p => string.Equals(p.Name, "start-info", StringComparison.Ordinal) && string.Equals(p.Value, "\"application/soap+xml\"", StringComparison.Ordinal));
    }

    [Fact]
    public void MtomXmlContent_defaults_and_argument_validation()
    {
        MtomHttpDoc sample = CreateSample();

        using (MtomXmlContent defaultContent = MtomXmlContent.Create(sample, MtomHttpDocContext.Default))
        {
            Assert.Equal("application/xml", defaultContent.StartInfo);
            Assert.False(string.IsNullOrEmpty(defaultContent.Boundary));
            Assert.False(string.IsNullOrEmpty(defaultContent.StartContentId));
            Assert.Null(defaultContent.Limits);
            Assert.True(defaultContent.IsMtomContent());
        }

        using (MtomXmlContent fallbackContent = MtomXmlContent.Create(sample, MtomHttpDocContext.Default, startInfo: ""))
        {
            Assert.Equal("application/xml", fallbackContent.StartInfo);
        }

        Assert.Throws<ArgumentNullException>(() => MtomXmlContent.Create(sample, (XmlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => MtomXmlContent.Create(sample, typeof(MtomHttpDoc), (XmlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => MtomXmlContent.Create(sample, (Type)null!, MtomHttpDocContext.Default));
        Assert.Throws<ArgumentException>(() => MtomXmlContent.Create("wrong", typeof(MtomHttpDoc), MtomHttpDocContext.Default));
        Assert.Throws<ArgumentException>(() => MtomXmlContent.Create(sample, MtomHttpDocContext.Default, boundary: "bad\r\nboundary"));
        Assert.Throws<ArgumentException>(() => MtomXmlContent.Create(sample, MtomHttpDocContext.Default, startInfo: "bad\r\ninfo"));
    }

    [Fact]
    public async Task MtomXmlContent_unregistered_context_type_fails_before_writing_bytes()
    {
        var unregistered = new UnregisteredMtomDoc { Name = "x" };
        using MtomXmlContent content = MtomXmlContent.Create(unregistered, MtomHttpDocContext.Default);

        using var syncOut = new MemoryStream();
        Assert.Throws<InvalidOperationException>(() => content.CopyTo(syncOut, context: null, CancellationToken.None));
        Assert.Equal(0, syncOut.Length);

        using var asyncOut = new MemoryStream();
        await Assert.ThrowsAsync<InvalidOperationException>(() => content.CopyToAsync(asyncOut));
        Assert.Equal(0, asyncOut.Length);
    }

    [Fact]
    public async Task MtomXmlContent_reflection_and_context_roundtrip_sync_and_async_with_xop_externalization()
    {
        byte[] streamedBytes = MakeBytes(4096, 9);

        // Reflection generic async + sync
        {
            MtomHttpDoc doc = CreateSample("REF-1", streamedBytes);
            using MtomXmlContent content = MtomXmlContent.Create(doc, new XmlSerializerOptions(), startInfo: "application/soap+xml");
            using var wire = new MemoryStream();
            await content.CopyToAsync(wire);
            wire.Position = 0;

            using var respContent = new StreamContent(wire);
            respContent.Headers.ContentType = MediaTypeHeaderValue.Parse(content.Headers.ContentType!.ToString());
            using XmlMtomDeserializationResult<MtomHttpDoc> result = await respContent.ReadFromMtomXmlAsync<MtomHttpDoc>();

            Assert.NotNull(result.Value);
            Assert.Equal("REF-1", result.Value.Id);
            Assert.Equal(doc.SmallNote, result.Value.SmallNote);
            Assert.Equal(doc.Payload, result.Value.Payload);
            Assert.Equal(streamedBytes, ReadAllBytes(result.Value.StreamedAttachment));
            Assert.Equal("application/soap+xml", result.Package.StartInfo);
            Assert.True(result.Package.AttachmentContentIds.Count >= 2);
        }

        // Reflection non-generic sync
        {
            MtomHttpDoc doc = CreateSample("REF-SYNC", streamedBytes);
            using MtomXmlContent content = MtomXmlContent.Create((object)doc, typeof(MtomHttpDoc));
            using var wire = new MemoryStream();
            content.CopyTo(wire, context: null, CancellationToken.None);
            wire.Position = 0;

            using var respContent = new StreamContent(wire);
            respContent.Headers.ContentType = MediaTypeHeaderValue.Parse(content.Headers.ContentType!.ToString());
            using XmlMtomDeserializationResult<MtomHttpDoc> result = await respContent.ReadFromMtomXmlAsync<MtomHttpDoc>();

            Assert.NotNull(result.Value);
            Assert.Equal("REF-SYNC", result.Value.Id);
            Assert.Equal(doc.Payload, result.Value.Payload);
            Assert.Equal(streamedBytes, ReadAllBytes(result.Value.StreamedAttachment));
            Assert.True(result.Package.AttachmentContentIds.Count >= 2);
        }

        // Context generic async
        {
            MtomHttpDoc doc = CreateSample("CTX-ASYNC", streamedBytes);
            using MtomXmlContent content = MtomXmlContent.Create(doc, MtomHttpDocContext.Default);
            using var wire = new MemoryStream();
            await content.CopyToAsync(wire);
            wire.Position = 0;

            using var respContent = new StreamContent(wire);
            respContent.Headers.ContentType = MediaTypeHeaderValue.Parse(content.Headers.ContentType!.ToString());
            using XmlMtomDeserializationResult<MtomHttpDoc> result =
                await respContent.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);

            Assert.NotNull(result.Value);
            Assert.Equal("CTX-ASYNC", result.Value.Id);
            Assert.Equal(doc.Payload, result.Value.Payload);
            Assert.Equal(streamedBytes, ReadAllBytes(result.Value.StreamedAttachment));
            Assert.True(result.Package.AttachmentContentIds.Count >= 2);
        }

        // Context non-generic sync
        {
            MtomHttpDoc doc = CreateSample("CTX-SYNC", streamedBytes);
            using MtomXmlContent content = MtomXmlContent.Create((object)doc, typeof(MtomHttpDoc), MtomHttpDocContext.Default);
            using var wire = new MemoryStream();
            content.CopyTo(wire, context: null, CancellationToken.None);
            wire.Position = 0;

            using var respContent = new StreamContent(wire);
            respContent.Headers.ContentType = MediaTypeHeaderValue.Parse(content.Headers.ContentType!.ToString());
            using XmlMtomDeserializationResult<MtomHttpDoc> result =
                await respContent.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);

            Assert.NotNull(result.Value);
            Assert.Equal("CTX-SYNC", result.Value.Id);
            Assert.Equal(doc.Payload, result.Value.Payload);
            Assert.Equal(streamedBytes, ReadAllBytes(result.Value.StreamedAttachment));
            Assert.True(result.Package.AttachmentContentIds.Count >= 2);
        }
    }

    [Fact]
    public async Task MtomPackageContent_supports_async_sync_explicit_complete_and_error_cases()
    {
        byte[] pdfBytes = MakeBytes(3072, 11);
        const string soapEnvelope = "<soap:Envelope xmlns:soap=\"http://www.w3.org/2003/05/soap-envelope\"><soap:Body/></soap:Envelope>";

        // Async delegate (default startInfo = application/soap+xml)
        using (var asyncPkg = new MtomPackageContent(async (writer, ct) =>
               {
                   await using Stream root = await writer.OpenRootXmlStreamAsync(ct).ConfigureAwait(false);
                   await root.WriteAsync(Encoding.UTF8.GetBytes(soapEnvelope), ct).ConfigureAwait(false);
                   writer.RegisterAttachment(new MemoryStream(pdfBytes, writable: false), "application/pdf");
               }))
        {
            Assert.Equal("application/soap+xml", asyncPkg.StartInfo);
            Assert.True(asyncPkg.IsMtomContent());

            using var syncStream = new MemoryStream();
            Assert.Throws<NotSupportedException>(() => asyncPkg.CopyTo(syncStream, context: null, CancellationToken.None));

            using var wire = new MemoryStream();
            await asyncPkg.CopyToAsync(wire);
            wire.Position = 0;

            using var incoming = new StreamContent(wire);
            incoming.Headers.ContentType = MediaTypeHeaderValue.Parse(asyncPkg.Headers.ContentType!.ToString());
            using XmlMtomPackageReader pkg = await incoming.ReadMtomPackageAsync();
            Assert.Equal("application/soap+xml", pkg.StartInfo);
            Assert.Equal(soapEnvelope, Encoding.UTF8.GetString(pkg.RootXmlBytes.Span));
            string cid = Assert.Single(pkg.AttachmentContentIds);
            Assert.True(pkg.Resolver.TryOpenAttachment(cid, out Stream? attStream));
            using (attStream)
            {
                Assert.Equal(pdfBytes, ReadAllBytes(attStream));
            }
        }

        // Sync delegate works for both CopyTo and CopyToAsync, and explicit Complete is idempotent
        using (var syncPkg = new MtomPackageContent(writer =>
               {
                   using (Stream root = writer.OpenRootXmlStream())
                   {
                       root.Write(Encoding.UTF8.GetBytes(soapEnvelope));
                   }
                   writer.RegisterAttachment(pdfBytes, "application/pdf");
                   writer.Complete();
               }))
        {
            using var wireSync = new MemoryStream();
            syncPkg.CopyTo(wireSync, context: null, CancellationToken.None);
            wireSync.Position = 0;

            using var incomingSync = new StreamContent(wireSync);
            incomingSync.Headers.ContentType = MediaTypeHeaderValue.Parse(syncPkg.Headers.ContentType!.ToString());
            using XmlMtomPackageReader pkgSync = await incomingSync.ReadMtomPackageAsync();
            Assert.Equal(soapEnvelope, Encoding.UTF8.GetString(pkgSync.RootXmlBytes.Span));
            string cidSync = Assert.Single(pkgSync.AttachmentContentIds);
            Assert.True(pkgSync.Resolver.TryReadAttachmentBytes(cidSync, out ReadOnlyMemory<byte> rawBytes));
            Assert.Equal(pdfBytes, rawBytes.ToArray());

            using var wireAsync = new MemoryStream();
            await syncPkg.CopyToAsync(wireAsync);
            wireAsync.Position = 0;

            using var incomingAsync = new StreamContent(wireAsync);
            incomingAsync.Headers.ContentType = MediaTypeHeaderValue.Parse(syncPkg.Headers.ContentType!.ToString());
            using XmlMtomPackageReader pkgAsync = await incomingAsync.ReadMtomPackageAsync();
            Assert.Equal(soapEnvelope, Encoding.UTF8.GetString(pkgAsync.RootXmlBytes.Span));
        }

        // Explicit CompleteAsync is idempotent
        using (var explicitComplete = new MtomPackageContent(async (writer, ct) =>
               {
                   await using Stream root = await writer.OpenRootXmlStreamAsync(ct).ConfigureAwait(false);
                   await root.WriteAsync("<Root/>"u8.ToArray(), ct).ConfigureAwait(false);
                   await writer.CompleteAsync(ct).ConfigureAwait(false);
               }))
        {
            using var wire = new MemoryStream();
            await explicitComplete.CopyToAsync(wire);
            wire.Position = 0;

            using var incoming = new StreamContent(wire);
            incoming.Headers.ContentType = MediaTypeHeaderValue.Parse(explicitComplete.Headers.ContentType!.ToString());
            using XmlMtomPackageReader pkg = await incoming.ReadMtomPackageAsync();
            Assert.Equal("<Root/>", Encoding.UTF8.GetString(pkg.RootXmlBytes.Span));
        }

        // Forgetting OpenRootXmlStream throws InvalidOperationException
        using (var missingRoot = new MtomPackageContent(static _ => { }))
        {
            using var wire = new MemoryStream();
            Assert.Throws<InvalidOperationException>(() => missingRoot.CopyTo(wire, context: null, CancellationToken.None));
        }

        Assert.Throws<ArgumentNullException>(() => new MtomPackageContent((Func<XmlMtomPackageWriter, CancellationToken, ValueTask>)null!));
        Assert.Throws<ArgumentNullException>(() => new MtomPackageContent((Action<XmlMtomPackageWriter>)null!));
    }

    [Fact]
    public async Task HttpClientMtomExtensions_roundtrip_all_overloads_stream_headers_read_and_spill_after_response_dispose()
    {
        var handler = new EchoMtomHandler();
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://mtom.local/") };

        byte[] streamedBytes = MakeBytes(4096, 17);
        var spillLimits = new XmlXopLimits { MaxInMemoryPartBytes = 256 };

        // POST (string + Uri, reflection + context)
        using (HttpResponseMessage r1 = await client.PostAsMtomXmlAsync("doc", CreateSample("POST-STR-REF", streamedBytes), new XmlSerializerOptions(), spillLimits, "application/soap+xml"))
        {
            r1.EnsureSuccessStatusCode();
            Assert.False(handler.LastResponseStreamRead, "POST must use HttpCompletionOption.ResponseHeadersRead.");
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r1.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(limits: spillLimits);
            Assert.True(handler.LastResponseStreamRead);
            Assert.Equal("POST-STR-REF", res.Value!.Id);
            Assert.Equal(streamedBytes, ReadAllBytes(res.Value.StreamedAttachment));
        }

        using (HttpResponseMessage r2 = await client.PostAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("POST-URI-REF", streamedBytes), options: null))
        {
            r2.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r2.Content.ReadFromMtomXmlAsync<MtomHttpDoc>();
            Assert.Equal("POST-URI-REF", res.Value!.Id);
        }

        using (HttpResponseMessage r3 = await client.PostAsMtomXmlAsync("doc", CreateSample("POST-STR-CTX", streamedBytes), MtomHttpDocContext.Default, spillLimits, "application/soap+xml"))
        {
            r3.EnsureSuccessStatusCode();
            Assert.False(handler.LastResponseStreamRead);
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r3.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default, spillLimits);
            Assert.Equal("POST-STR-CTX", res.Value!.Id);
            Assert.Equal(streamedBytes, ReadAllBytes(res.Value.StreamedAttachment));
        }

        using (HttpResponseMessage r4 = await client.PostAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("POST-URI-CTX", streamedBytes), MtomHttpDocContext.Default))
        {
            r4.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r4.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);
            Assert.Equal("POST-URI-CTX", res.Value!.Id);
        }

        // PUT (string + Uri, reflection + context)
        using (HttpResponseMessage p1 = await client.PutAsMtomXmlAsync("doc", CreateSample("PUT-STR-REF", streamedBytes), new XmlSerializerOptions(), spillLimits))
        {
            p1.EnsureSuccessStatusCode();
            Assert.False(handler.LastResponseStreamRead, "PUT must use HttpCompletionOption.ResponseHeadersRead.");
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p1.Content.ReadFromMtomXmlAsync<MtomHttpDoc>();
            Assert.Equal("PUT-STR-REF", res.Value!.Id);
        }

        using (HttpResponseMessage p2 = await client.PutAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("PUT-URI-REF", streamedBytes), options: null))
        {
            p2.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p2.Content.ReadFromMtomXmlAsync<MtomHttpDoc>();
            Assert.Equal("PUT-URI-REF", res.Value!.Id);
        }

        using (HttpResponseMessage p3 = await client.PutAsMtomXmlAsync("doc", CreateSample("PUT-STR-CTX", streamedBytes), MtomHttpDocContext.Default))
        {
            p3.EnsureSuccessStatusCode();
            Assert.False(handler.LastResponseStreamRead);
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p3.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);
            Assert.Equal("PUT-STR-CTX", res.Value!.Id);
        }

        using (HttpResponseMessage p4 = await client.PutAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("PUT-URI-CTX", streamedBytes), MtomHttpDocContext.Default))
        {
            p4.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p4.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);
            Assert.Equal("PUT-URI-CTX", res.Value!.Id);
        }

        // GET (string + Uri, reflection + context + package) — survives response disposal with temp-file spill
        using (XmlMtomDeserializationResult<MtomHttpDoc> g1 = await client.GetFromMtomXmlAsync<MtomHttpDoc>("doc", new XmlSerializerOptions(), spillLimits))
        {
            Assert.True(handler.LastResponseDisposed, "GET should dispose HttpResponseMessage after reading/spilling.");
            Assert.Equal("PUT-URI-CTX", g1.Value!.Id);
            Assert.Equal(streamedBytes, ReadAllBytes(g1.Value.StreamedAttachment));
        }

        using (XmlMtomDeserializationResult<MtomHttpDoc> g2 = await client.GetFromMtomXmlAsync<MtomHttpDoc>(new Uri("https://mtom.local/doc"), options: null, limits: spillLimits))
        {
            Assert.Equal("PUT-URI-CTX", g2.Value!.Id);
            Assert.Equal(streamedBytes, ReadAllBytes(g2.Value.StreamedAttachment));
        }

        using (XmlMtomDeserializationResult<MtomHttpDoc> g3 = await client.GetFromMtomXmlAsync<MtomHttpDoc>("doc", MtomHttpDocContext.Default, spillLimits))
        {
            Assert.True(handler.LastResponseDisposed);
            Assert.Equal("PUT-URI-CTX", g3.Value!.Id);
            Assert.Equal(streamedBytes, ReadAllBytes(g3.Value.StreamedAttachment));
        }

        using (XmlMtomDeserializationResult<MtomHttpDoc> g4 = await client.GetFromMtomXmlAsync<MtomHttpDoc>(new Uri("https://mtom.local/doc"), MtomHttpDocContext.Default, spillLimits))
        {
            Assert.Equal("PUT-URI-CTX", g4.Value!.Id);
            Assert.Equal(streamedBytes, ReadAllBytes(g4.Value.StreamedAttachment));
        }

        using (XmlMtomPackageReader pkg1 = await client.GetMtomPackageAsync("doc", spillLimits))
        {
            Assert.True(handler.LastResponseDisposed);
            Assert.True(pkg1.AttachmentContentIds.Count >= 2);
            foreach (string cid in pkg1.AttachmentContentIds)
            {
                Assert.True(pkg1.Resolver.TryOpenAttachment(cid, out Stream? s));
                using (s)
                {
                    Assert.True(ReadAllBytes(s).Length > 0);
                }
            }
        }

        using (XmlMtomPackageReader pkg2 = await client.GetMtomPackageAsync(new Uri("https://mtom.local/doc"), spillLimits))
        {
            Assert.True(pkg2.AttachmentContentIds.Count >= 2);
        }

        // Non-success status throws HttpRequestException
        handler.StatusCode = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetFromMtomXmlAsync<MtomHttpDoc>("doc", MtomHttpDocContext.Default));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetMtomPackageAsync("doc"));
    }

    [Theory]
    [InlineData("multipart/related; type=\"application/xop+xml\"; boundary=\"b1\"", true)]
    [InlineData("MULTIPART/RELATED; TYPE=\"APPLICATION/XOP+XML\"; boundary=\"b1\"", true)]
    [InlineData("multipart/related; type=\"application/xop+xml\"; boundary=b1", true)]
    [InlineData("multipart/related; type=\"application/dicom\"; boundary=\"b1\"", false)]
    [InlineData("multipart/related; boundary=\"b1\"", false)]
    [InlineData("multipart/related; type=\"application/xop+xml\"; type=\"application/xop+xml\"; boundary=\"b1\"", false)]
    [InlineData("application/xml; charset=utf-8", false)]
    [InlineData("application/soap+xml; charset=utf-8", false)]
    [InlineData(null, false)]
    public void IsMtomContent_matches_w3c_xop_media_type(string? headerValue, bool expected)
    {
        using var content = new ByteArrayContent([]);
        if (headerValue is not null)
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(headerValue);
        }
        Assert.Equal(expected, content.IsMtomContent());
    }

    [Fact]
    public async Task ReadAsMultipartReaderAsync_streams_wado_rs_dicom_parts_closes_stream_and_enforces_quotas()
    {
        byte[] frame1 = MakeBytes(1024, 3);
        byte[] frame2 = MakeBytes(2048, 7);
        const string boundary = "wado-bound-1";

        byte[] payload = BuildMultipartBody(
            boundary,
            ("application/dicom", "<frame-1>", frame1),
            ("application/dicom", "<frame-2>", frame2));

        // Zero-spill streaming + DisposeAsync closes underlying stream
        var trackingAsync = new TrackingReadStream(payload);
        using (var content = new StreamContent(trackingAsync))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; type=\"application/dicom\"; boundary=\"{boundary}\"");
            Assert.False(content.IsMtomContent());

            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync();
            Assert.False(trackingAsync.Disposed);

            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s1);
            Assert.Equal("application/dicom", s1.ContentType);
            Assert.Equal(frame1, ReadAllBytes(s1.Body));

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s2);
            Assert.Equal("application/dicom", s2.ContentType);
            Assert.Equal(frame2, ReadAllBytes(s2.Body));

            Assert.Null(await reader.ReadNextSectionAsync());
        }
        Assert.True(trackingAsync.Disposed, "DisposeAsync on XmlMultipartReader must dispose the underlying HTTP stream.");

        // Unquoted boundary + synchronous Dispose closes stream
        var trackingSync = new TrackingReadStream(payload);
        using (var content = new StreamContent(trackingSync))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/mixed; boundary={boundary}");
            using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync();
            Assert.NotNull(reader.ReadNextSection());
        }
        Assert.True(trackingSync.Disposed, "Dispose on XmlMultipartReader must dispose the underlying HTTP stream.");

        // Escaped quoted boundary
        const string escapedBoundary = "a\"b\\c";
        byte[] escapedPayload = BuildMultipartBody(escapedBoundary, ("application/octet-stream", "<p1>", frame1));
        using (var content = new ByteArrayContent(escapedPayload))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/related; boundary=\"a\\\"b\\\\c\"");
            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync();
            XmlMultipartSection? section = await reader.ReadNextSectionAsync();
            Assert.NotNull(section);
            Assert.Equal(frame1, ReadAllBytes(section.Body));
        }

        // Quota enforcement (MaxPartBodyBytes & MaxParts)
        using (var content = new ByteArrayContent(payload))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; type=\"application/dicom\"; boundary=\"{boundary}\"");
            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync(new XmlMultipartReaderOptions { MaxPartBodyBytes = 512 });
            XmlMultipartSection? section = await reader.ReadNextSectionAsync();
            Assert.NotNull(section);
            Assert.Throws<XmlProcessingException>(() => ReadAllBytes(section.Body));
        }

        using (var content = new ByteArrayContent(payload))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; type=\"application/dicom\"; boundary=\"{boundary}\"");
            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync(new XmlMultipartReaderOptions { MaxParts = 1 });
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            Assert.NotNull(s1);
            _ = ReadAllBytes(s1.Body);
            await Assert.ThrowsAsync<XmlProcessingException>(async () => await reader.ReadNextSectionAsync());
        }
    }

    [Fact]
    public async Task Invalid_headers_fail_fast_without_reading_stream_and_quotas_and_cancellation_are_enforced()
    {
        // Missing Content-Type
        await AssertFailFastAsync(null, expectMtom: true);
        await AssertFailFastAsync(null, expectMtom: false);

        // Non-multipart Content-Type
        await AssertFailFastAsync("application/xml", expectMtom: true);
        await AssertFailFastAsync("application/xml", expectMtom: false);

        // Missing boundary
        await AssertFailFastAsync("multipart/related; type=\"application/xop+xml\"", expectMtom: true);
        await AssertFailFastAsync("multipart/related; type=\"application/dicom\"", expectMtom: false);

        // Wrong type on MTOM
        await AssertFailFastAsync("multipart/related; type=\"application/dicom\"; boundary=\"b1\"", expectMtom: true);

        // Duplicate boundary / type parameters constructed via Parameters collection
        await AssertFailFastHeaderAsync(CreateDuplicateParamHeader("multipart/related", ("boundary", "\"b1\""), ("boundary", "\"b2\""), ("type", "\"application/xop+xml\"")), expectMtom: true);
        await AssertFailFastHeaderAsync(CreateDuplicateParamHeader("multipart/related", ("boundary", "\"b1\""), ("type", "\"application/xop+xml\""), ("type", "\"application/xop+xml\"")), expectMtom: true);
        await AssertFailFastHeaderAsync(CreateDuplicateParamHeader("multipart/related", ("boundary", "\"b1\""), ("boundary", "\"b2\"")), expectMtom: false);

        // Empty quoted boundary and oversized (>256) boundary
        await AssertFailFastAsync("multipart/related; type=\"application/xop+xml\"; boundary=\"\"", expectMtom: true);
        await AssertFailFastAsync("multipart/related; type=\"application/dicom\"; boundary=\"\"", expectMtom: false);
        string tooLongBoundary = new('b', 257);
        await AssertFailFastAsync($"multipart/related; type=\"application/xop+xml\"; boundary=\"{tooLongBoundary}\"", expectMtom: true);
        await AssertFailFastAsync($"multipart/related; boundary=\"{tooLongBoundary}\"", expectMtom: false);

        // XmlXopLimits quota violation on ReadFromMtomXmlAsync / ReadMtomPackageAsync
        MtomHttpDoc doc = CreateSample("QUOTA", MakeBytes(2048, 5));
        using MtomXmlContent oversized = MtomXmlContent.Create(doc, MtomHttpDocContext.Default);
        using var wire = new MemoryStream();
        await oversized.CopyToAsync(wire);
        wire.Position = 0;

        using (var incoming = new StreamContent(wire))
        {
            incoming.Headers.ContentType = MediaTypeHeaderValue.Parse(oversized.Headers.ContentType!.ToString());
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                incoming.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default, new XmlXopLimits { MaxPartBytes = 256 }));
        }

        // Pre-canceled CancellationToken
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var validContent = new ByteArrayContent([]);
        validContent.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/related; type=\"application/xop+xml\"; boundary=\"b1\"");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validContent.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default, cancellationToken: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validContent.ReadMtomPackageAsync(cancellationToken: cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => validContent.ReadAsMultipartReaderAsync(cancellationToken: cts.Token));
    }

    private static MediaTypeHeaderValue CreateDuplicateParamHeader(string mediaType, params (string Name, string Value)[] parameters)
    {
        var header = new MediaTypeHeaderValue(mediaType);
        foreach ((string name, string value) in parameters)
        {
            header.Parameters.Add(new NameValueHeaderValue(name, value));
        }
        return header;
    }

    private static Task AssertFailFastAsync(string? headerValue, bool expectMtom) =>
        AssertFailFastHeaderAsync(headerValue is null ? null : MediaTypeHeaderValue.Parse(headerValue), expectMtom);

    private static async Task AssertFailFastHeaderAsync(MediaTypeHeaderValue? header, bool expectMtom)
    {
        var content = new FailIfReadHttpContent(header);
        using (content)
        {
            if (expectMtom)
            {
                await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadMtomPackageAsync());
                await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default));
            }
            else
            {
                await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadAsMultipartReaderAsync());
            }
            Assert.False(content.StreamRequested, "Invalid Content-Type header must fail before reading the body stream.");
        }
    }

    private static byte[] BuildMultipartBody(string boundary, params (string ContentType, string ContentId, byte[] Body)[] parts)
    {
        using var ms = new MemoryStream();
        foreach ((string ct, string cid, byte[] body) in parts)
        {
            byte[] header = Encoding.ASCII.GetBytes($"--{boundary}\r\nContent-Type: {ct}\r\nContent-ID: {cid}\r\nContent-Transfer-Encoding: binary\r\n\r\n");
            ms.Write(header);
            ms.Write(body);
            ms.Write("\r\n"u8);
        }
        ms.Write(Encoding.ASCII.GetBytes($"--{boundary}--\r\n"));
        return ms.ToArray();
    }

    private sealed class FailIfReadHttpContent : HttpContent
    {
        public bool StreamRequested { get; private set; }

        public FailIfReadHttpContent(MediaTypeHeaderValue? contentType)
        {
            Headers.ContentType = contentType;
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
        {
            StreamRequested = true;
            throw new InvalidOperationException("Body stream should not have been requested.");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new InvalidOperationException("Body stream should not have been serialized.");

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private sealed class TrackingReadStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public bool Disposed { get; private set; }
        public bool WasRead { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            WasRead = true;
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            WasRead = true;
            return base.Read(buffer);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WasRead = true;
            return base.ReadAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Disposed = true;
            return base.DisposeAsync();
        }
    }

    private sealed class EchoMtomHandler : HttpMessageHandler
    {
        private byte[] _lastPayload = [];
        private string? _lastContentType;
        private TrackingReadStream? _lastResponseStream;

        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;
        public bool LastResponseStreamRead => _lastResponseStream?.WasRead ?? false;
        public bool LastResponseDisposed => _lastResponseStream?.Disposed ?? false;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                _lastContentType = request.Content.Headers.ContentType?.ToString();
                _lastPayload = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            }

            _lastResponseStream = new TrackingReadStream(_lastPayload);
            var response = new HttpResponseMessage(StatusCode)
            {
                Content = new StreamContent(_lastResponseStream)
            };
            if (_lastContentType is not null)
            {
                response.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(_lastContentType);
            }
            return response;
        }
    }
}
