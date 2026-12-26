using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using CoreXml.Mtom;
using CoreXml.Serialization;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
        stream.ShouldNotBeNull();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    [Test]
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

        content.Boundary.ShouldBe("custom-bound-01");
        content.StartContentId.ShouldBe("root-part@example.org");
        content.StartInfo.ShouldBe("application/soap+xml");
        content.Value.ShouldBeSameAs(sample);
        content.ObjectType.ShouldBe(typeof(MtomHttpDoc));
        content.Context.ShouldBeSameAs(MtomHttpDocContext.Default);
        content.Options.ShouldBeNull();

        XmlXopLimits? snapshot = content.Limits;
        snapshot.ShouldNotBeNull();
        snapshot.MaxParts.ShouldBe(16);
        snapshot.MaxInMemoryPartBytes.ShouldBe(512);

        // Mutating snapshot must not affect internal limits
        snapshot.MaxParts = 2;
        content.Limits!.MaxParts.ShouldBe(16);

        content.IsMtomContent().ShouldBeTrue();
        MediaTypeHeaderValue? ct = content.Headers.ContentType;
        ct.ShouldNotBeNull();
        ct.MediaType.ShouldBe("multipart/related");
        ct.Parameters.Any(p => string.Equals(p.Name, "type", StringComparison.Ordinal) && string.Equals(p.Value, "\"application/xop+xml\"", StringComparison.Ordinal)).ShouldBeTrue();
        ct.Parameters.Any(p => string.Equals(p.Name, "boundary", StringComparison.Ordinal) && string.Equals(p.Value, "\"custom-bound-01\"", StringComparison.Ordinal)).ShouldBeTrue();
        ct.Parameters.Any(p => string.Equals(p.Name, "start", StringComparison.Ordinal) && string.Equals(p.Value, "\"<root-part@example.org>\"", StringComparison.Ordinal)).ShouldBeTrue();
        ct.Parameters.Any(p => string.Equals(p.Name, "start-info", StringComparison.Ordinal) && string.Equals(p.Value, "\"application/soap+xml\"", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void MtomXmlContent_defaults_and_argument_validation()
    {
        MtomHttpDoc sample = CreateSample();

        using (MtomXmlContent defaultContent = MtomXmlContent.Create(sample, MtomHttpDocContext.Default))
        {
            defaultContent.StartInfo.ShouldBe("application/xml");
            string.IsNullOrEmpty(defaultContent.Boundary).ShouldBeFalse();
            string.IsNullOrEmpty(defaultContent.StartContentId).ShouldBeFalse();
            defaultContent.Limits.ShouldBeNull();
            defaultContent.IsMtomContent().ShouldBeTrue();
        }

        using (MtomXmlContent fallbackContent = MtomXmlContent.Create(sample, MtomHttpDocContext.Default, startInfo: ""))
        {
            fallbackContent.StartInfo.ShouldBe("application/xml");
        }

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => MtomXmlContent.Create(sample, (XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => MtomXmlContent.Create(sample, typeof(MtomHttpDoc), (XmlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => MtomXmlContent.Create(sample, (Type)null!, MtomHttpDocContext.Default));
        Assert.Throws<ArgumentException>(() => MtomXmlContent.Create("wrong", typeof(MtomHttpDoc), MtomHttpDocContext.Default));
        Assert.Throws<ArgumentException>(() => MtomXmlContent.Create(sample, MtomHttpDocContext.Default, boundary: "bad\r\nboundary"));
        Assert.Throws<ArgumentException>(() => MtomXmlContent.Create(sample, MtomHttpDocContext.Default, startInfo: "bad\r\ninfo"));
    }

    [Test]
    public async Task MtomXmlContent_unregistered_context_type_fails_before_writing_bytes()
    {
        var unregistered = new UnregisteredMtomDoc { Name = "x" };
        using MtomXmlContent content = MtomXmlContent.Create(unregistered, MtomHttpDocContext.Default);

        using var syncOut = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => content.CopyTo(syncOut, context: null, CancellationToken.None));
        syncOut.Length.ShouldBe(0);

        using var asyncOut = new MemoryStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => content.CopyToAsync(asyncOut));
        asyncOut.Length.ShouldBe(0);
    }

    [Test]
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

            result.Value.ShouldNotBeNull();
            result.Value.Id.ShouldBe("REF-1");
            result.Value.SmallNote.ShouldBe(doc.SmallNote);
            result.Value.Payload.ShouldBe(doc.Payload);
            ReadAllBytes(result.Value.StreamedAttachment).ShouldBe(streamedBytes);
            result.Package.StartInfo.ShouldBe("application/soap+xml");
            (result.Package.AttachmentContentIds.Count >= 2).ShouldBeTrue();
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

            result.Value.ShouldNotBeNull();
            result.Value.Id.ShouldBe("REF-SYNC");
            result.Value.Payload.ShouldBe(doc.Payload);
            ReadAllBytes(result.Value.StreamedAttachment).ShouldBe(streamedBytes);
            (result.Package.AttachmentContentIds.Count >= 2).ShouldBeTrue();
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

            result.Value.ShouldNotBeNull();
            result.Value.Id.ShouldBe("CTX-ASYNC");
            result.Value.Payload.ShouldBe(doc.Payload);
            ReadAllBytes(result.Value.StreamedAttachment).ShouldBe(streamedBytes);
            (result.Package.AttachmentContentIds.Count >= 2).ShouldBeTrue();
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

            result.Value.ShouldNotBeNull();
            result.Value.Id.ShouldBe("CTX-SYNC");
            result.Value.Payload.ShouldBe(doc.Payload);
            ReadAllBytes(result.Value.StreamedAttachment).ShouldBe(streamedBytes);
            (result.Package.AttachmentContentIds.Count >= 2).ShouldBeTrue();
        }
    }

    [Test]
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
            asyncPkg.StartInfo.ShouldBe("application/soap+xml");
            asyncPkg.IsMtomContent().ShouldBeTrue();

            using var syncStream = new MemoryStream();
            ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => asyncPkg.CopyTo(syncStream, context: null, CancellationToken.None));

            using var wire = new MemoryStream();
            await asyncPkg.CopyToAsync(wire);
            wire.Position = 0;

            using var incoming = new StreamContent(wire);
            incoming.Headers.ContentType = MediaTypeHeaderValue.Parse(asyncPkg.Headers.ContentType!.ToString());
            using XmlMtomPackageReader pkg = await incoming.ReadMtomPackageAsync();
            pkg.StartInfo.ShouldBe("application/soap+xml");
            Encoding.UTF8.GetString(pkg.RootXmlBytes.Span).ShouldBe(soapEnvelope);
            string cid = pkg.AttachmentContentIds.ShouldHaveSingleItem();
            pkg.Resolver.TryOpenAttachment(cid, out Stream? attStream).ShouldBeTrue();
            using (attStream)
            {
                ReadAllBytes(attStream).ShouldBe(pdfBytes);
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
            Encoding.UTF8.GetString(pkgSync.RootXmlBytes.Span).ShouldBe(soapEnvelope);
            string cidSync = pkgSync.AttachmentContentIds.ShouldHaveSingleItem();
            pkgSync.Resolver.TryReadAttachmentBytes(cidSync, out ReadOnlyMemory<byte> rawBytes).ShouldBeTrue();
            rawBytes.ToArray().ShouldBe(pdfBytes);

            using var wireAsync = new MemoryStream();
            await syncPkg.CopyToAsync(wireAsync);
            wireAsync.Position = 0;

            using var incomingAsync = new StreamContent(wireAsync);
            incomingAsync.Headers.ContentType = MediaTypeHeaderValue.Parse(syncPkg.Headers.ContentType!.ToString());
            using XmlMtomPackageReader pkgAsync = await incomingAsync.ReadMtomPackageAsync();
            Encoding.UTF8.GetString(pkgAsync.RootXmlBytes.Span).ShouldBe(soapEnvelope);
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
            Encoding.UTF8.GetString(pkg.RootXmlBytes.Span).ShouldBe("<Root/>");
        }

        // Forgetting OpenRootXmlStream throws InvalidOperationException
        using (var missingRoot = new MtomPackageContent(static _ => { }))
        {
            using var wire = new MemoryStream();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => missingRoot.CopyTo(wire, context: null, CancellationToken.None));
        }

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new MtomPackageContent((Func<XmlMtomPackageWriter, CancellationToken, ValueTask>)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => new MtomPackageContent((Action<XmlMtomPackageWriter>)null!));
    }

    [Test]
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
            handler.LastResponseStreamRead.ShouldBeFalse("POST must use HttpCompletionOption.ResponseHeadersRead.");
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r1.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(limits: spillLimits);
            handler.LastResponseStreamRead.ShouldBeTrue();
            res.Value!.Id.ShouldBe("POST-STR-REF");
            ReadAllBytes(res.Value.StreamedAttachment).ShouldBe(streamedBytes);
        }

        using (HttpResponseMessage r2 = await client.PostAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("POST-URI-REF", streamedBytes), options: null))
        {
            r2.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r2.Content.ReadFromMtomXmlAsync<MtomHttpDoc>();
            res.Value!.Id.ShouldBe("POST-URI-REF");
        }

        using (HttpResponseMessage r3 = await client.PostAsMtomXmlAsync("doc", CreateSample("POST-STR-CTX", streamedBytes), MtomHttpDocContext.Default, spillLimits, "application/soap+xml"))
        {
            r3.EnsureSuccessStatusCode();
            handler.LastResponseStreamRead.ShouldBeFalse();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r3.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default, spillLimits);
            res.Value!.Id.ShouldBe("POST-STR-CTX");
            ReadAllBytes(res.Value.StreamedAttachment).ShouldBe(streamedBytes);
        }

        using (HttpResponseMessage r4 = await client.PostAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("POST-URI-CTX", streamedBytes), MtomHttpDocContext.Default))
        {
            r4.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await r4.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);
            res.Value!.Id.ShouldBe("POST-URI-CTX");
        }

        // PUT (string + Uri, reflection + context)
        using (HttpResponseMessage p1 = await client.PutAsMtomXmlAsync("doc", CreateSample("PUT-STR-REF", streamedBytes), new XmlSerializerOptions(), spillLimits))
        {
            p1.EnsureSuccessStatusCode();
            handler.LastResponseStreamRead.ShouldBeFalse("PUT must use HttpCompletionOption.ResponseHeadersRead.");
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p1.Content.ReadFromMtomXmlAsync<MtomHttpDoc>();
            res.Value!.Id.ShouldBe("PUT-STR-REF");
        }

        using (HttpResponseMessage p2 = await client.PutAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("PUT-URI-REF", streamedBytes), options: null))
        {
            p2.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p2.Content.ReadFromMtomXmlAsync<MtomHttpDoc>();
            res.Value!.Id.ShouldBe("PUT-URI-REF");
        }

        using (HttpResponseMessage p3 = await client.PutAsMtomXmlAsync("doc", CreateSample("PUT-STR-CTX", streamedBytes), MtomHttpDocContext.Default))
        {
            p3.EnsureSuccessStatusCode();
            handler.LastResponseStreamRead.ShouldBeFalse();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p3.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);
            res.Value!.Id.ShouldBe("PUT-STR-CTX");
        }

        using (HttpResponseMessage p4 = await client.PutAsMtomXmlAsync(new Uri("https://mtom.local/doc"), CreateSample("PUT-URI-CTX", streamedBytes), MtomHttpDocContext.Default))
        {
            p4.EnsureSuccessStatusCode();
            using XmlMtomDeserializationResult<MtomHttpDoc> res = await p4.Content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default);
            res.Value!.Id.ShouldBe("PUT-URI-CTX");
        }

        // GET (string + Uri, reflection + context + package) — survives response disposal with temp-file spill
        using (XmlMtomDeserializationResult<MtomHttpDoc> g1 = await client.GetFromMtomXmlAsync<MtomHttpDoc>("doc", new XmlSerializerOptions(), spillLimits))
        {
            handler.LastResponseDisposed.ShouldBeTrue("GET should dispose HttpResponseMessage after reading/spilling.");
            g1.Value!.Id.ShouldBe("PUT-URI-CTX");
            ReadAllBytes(g1.Value.StreamedAttachment).ShouldBe(streamedBytes);
        }

        using (XmlMtomDeserializationResult<MtomHttpDoc> g2 = await client.GetFromMtomXmlAsync<MtomHttpDoc>(new Uri("https://mtom.local/doc"), options: null, limits: spillLimits))
        {
            g2.Value!.Id.ShouldBe("PUT-URI-CTX");
            ReadAllBytes(g2.Value.StreamedAttachment).ShouldBe(streamedBytes);
        }

        using (XmlMtomDeserializationResult<MtomHttpDoc> g3 = await client.GetFromMtomXmlAsync<MtomHttpDoc>("doc", MtomHttpDocContext.Default, spillLimits))
        {
            handler.LastResponseDisposed.ShouldBeTrue();
            g3.Value!.Id.ShouldBe("PUT-URI-CTX");
            ReadAllBytes(g3.Value.StreamedAttachment).ShouldBe(streamedBytes);
        }

        using (XmlMtomDeserializationResult<MtomHttpDoc> g4 = await client.GetFromMtomXmlAsync<MtomHttpDoc>(new Uri("https://mtom.local/doc"), MtomHttpDocContext.Default, spillLimits))
        {
            g4.Value!.Id.ShouldBe("PUT-URI-CTX");
            ReadAllBytes(g4.Value.StreamedAttachment).ShouldBe(streamedBytes);
        }

        using (XmlMtomPackageReader pkg1 = await client.GetMtomPackageAsync("doc", spillLimits))
        {
            handler.LastResponseDisposed.ShouldBeTrue();
            (pkg1.AttachmentContentIds.Count >= 2).ShouldBeTrue();
            foreach (string cid in pkg1.AttachmentContentIds)
            {
                pkg1.Resolver.TryOpenAttachment(cid, out Stream? s).ShouldBeTrue();
                using (s)
                {
                    (ReadAllBytes(s).Length > 0).ShouldBeTrue();
                }
            }
        }

        using (XmlMtomPackageReader pkg2 = await client.GetMtomPackageAsync(new Uri("https://mtom.local/doc"), spillLimits))
        {
            (pkg2.AttachmentContentIds.Count >= 2).ShouldBeTrue();
        }

        // Non-success status throws HttpRequestException
        handler.StatusCode = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetFromMtomXmlAsync<MtomHttpDoc>("doc", MtomHttpDocContext.Default));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<HttpRequestException>(() => client.GetMtomPackageAsync("doc"));
    }
    [TestCase("multipart/related; type=\"application/xop+xml\"; boundary=\"b1\"",true)]
    [TestCase("MULTIPART/RELATED; TYPE=\"APPLICATION/XOP+XML\"; boundary=\"b1\"",true)]
    [TestCase("multipart/related; type=\"application/xop+xml\"; boundary=b1",true)]
    [TestCase("multipart/related; type=\"application/dicom\"; boundary=\"b1\"",false)]
    [TestCase("multipart/related; boundary=\"b1\"",false)]
    [TestCase("multipart/related; type=\"application/xop+xml\"; type=\"application/xop+xml\"; boundary=\"b1\"",false)]
    [TestCase("application/xml; charset=utf-8",false)]
    [TestCase("application/soap+xml; charset=utf-8",false)]
    [TestCase(null,false)]
    public void IsMtomContent_matches_w3c_xop_media_type(string? headerValue, bool expected)
    {
        using var content = new ByteArrayContent([]);
        if (headerValue is not null)
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(headerValue);
        }
        content.IsMtomContent().ShouldBe(expected);
    }

    [Test]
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
            content.IsMtomContent().ShouldBeFalse();

            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync();
            trackingAsync.Disposed.ShouldBeFalse();

            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1.ShouldNotBeNull();
            s1.ContentType.ShouldBe("application/dicom");
            ReadAllBytes(s1.Body).ShouldBe(frame1);

            XmlMultipartSection? s2 = await reader.ReadNextSectionAsync();
            s2.ShouldNotBeNull();
            s2.ContentType.ShouldBe("application/dicom");
            ReadAllBytes(s2.Body).ShouldBe(frame2);

            (await reader.ReadNextSectionAsync()).ShouldBeNull();
        }
        trackingAsync.Disposed.ShouldBeTrue("DisposeAsync on XmlMultipartReader must dispose the underlying HTTP stream.");

        // Unquoted boundary + synchronous Dispose closes stream
        var trackingSync = new TrackingReadStream(payload);
        using (var content = new StreamContent(trackingSync))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/mixed; boundary={boundary}");
            using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync();
            reader.ReadNextSection().ShouldNotBeNull();
        }
        trackingSync.Disposed.ShouldBeTrue("Dispose on XmlMultipartReader must dispose the underlying HTTP stream.");

        // Escaped quoted boundary
        const string escapedBoundary = "a\"b\\c";
        byte[] escapedPayload = BuildMultipartBody(escapedBoundary, ("application/octet-stream", "<p1>", frame1));
        using (var content = new ByteArrayContent(escapedPayload))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/related; boundary=\"a\\\"b\\\\c\"");
            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync();
            XmlMultipartSection? section = await reader.ReadNextSectionAsync();
            section.ShouldNotBeNull();
            ReadAllBytes(section.Body).ShouldBe(frame1);
        }

        // Quota enforcement (MaxPartBodyBytes & MaxParts)
        using (var content = new ByteArrayContent(payload))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; type=\"application/dicom\"; boundary=\"{boundary}\"");
            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync(new XmlMultipartReaderOptions { MaxPartBodyBytes = 512 });
            XmlMultipartSection? section = await reader.ReadNextSectionAsync();
            section.ShouldNotBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadAllBytes(section.Body));
        }

        using (var content = new ByteArrayContent(payload))
        {
            content.Headers.ContentType = MediaTypeHeaderValue.Parse($"multipart/related; type=\"application/dicom\"; boundary=\"{boundary}\"");
            await using XmlMultipartReader reader = await content.ReadAsMultipartReaderAsync(new XmlMultipartReaderOptions { MaxParts = 1 });
            XmlMultipartSection? s1 = await reader.ReadNextSectionAsync();
            s1.ShouldNotBeNull();
            _ = ReadAllBytes(s1.Body);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await reader.ReadNextSectionAsync());
        }
    }

    [Test]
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

        await Should.ThrowAsync<OperationCanceledException>(() => validContent.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default, cancellationToken: cts.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => validContent.ReadMtomPackageAsync(cancellationToken: cts.Token));
        await Should.ThrowAsync<OperationCanceledException>(() => validContent.ReadAsMultipartReaderAsync(cancellationToken: cts.Token));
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
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => content.ReadMtomPackageAsync());
                await Assert.ThrowsAsync<XmlProcessingException>(() => content.ReadFromMtomXmlAsync<MtomHttpDoc>(MtomHttpDocContext.Default));
            }
            else
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => content.ReadAsMultipartReaderAsync());
            }
            content.StreamRequested.ShouldBeFalse("Invalid Content-Type header must fail before reading the body stream.");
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
