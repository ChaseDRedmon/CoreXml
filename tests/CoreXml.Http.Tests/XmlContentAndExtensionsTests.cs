using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using CoreXml.AspNetCore;
using CoreXml.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Http.Tests;

[XmlRoot("HttpOrder", Namespace = "urn:stx:http:v1")]
public sealed class HttpOrderDto
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;

    [XmlElement("Customer", Namespace = "urn:stx:http:v1")]
    public string Customer { get; set; } = string.Empty;

    [XmlElement("Total", Namespace = "urn:stx:http:v1")]
    public decimal Total { get; set; }

    [XmlElement("Lines", Namespace = "urn:stx:http:v1")]
    public List<HttpOrderLineDto> Lines { get; set; } = [];
}

public sealed class HttpOrderLineDto
{
    [XmlAttribute("seq")]
    public int Sequence { get; set; }

    [XmlElement("Sku", Namespace = "urn:stx:http:v1")]
    public string Sku { get; set; } = string.Empty;

    [XmlElement("Price", Namespace = "urn:stx:http:v1")]
    public decimal Price { get; set; }
}

[XmlSerializable(typeof(HttpOrderDto))]
[XmlSerializable(typeof(HttpOrderLineDto))]
public sealed partial class HttpXmlTestContext : XmlSerializerContext;

public sealed class XmlContentAndExtensionsTests
{
    private static HttpOrderDto CreateSample(int lines = 3)
    {
        var list = new List<HttpOrderLineDto>(lines);
        decimal total = 0m;
        for (int i = 0; i < lines; i++)
        {
            decimal price = 10.50m + i;
            total += price;
            list.Add(new HttpOrderLineDto
            {
                Sequence = i + 1,
                Sku = string.Create(CultureInfo.InvariantCulture, $"ITEM-{i + 1:D4}"),
                Price = price,
            });
        }

        return new HttpOrderDto
        {
            Id = "ORD-42",
            Customer = "Café & Co <EU> \"HQ\"",
            Total = total,
            Lines = list,
        };
    }

    [Test]
    public async Task XmlContent_uses_default_utf8_media_type_and_streams_both_reflection_and_sourcegen()
    {
        HttpOrderDto sample = CreateSample();

        using XmlContent reflContent = XmlContent.Create(sample);
        (reflContent.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        (reflContent.Headers.ContentType?.CharSet).ShouldBe("utf-8");
        reflContent.Headers.ContentLength.ShouldBeNull(); // TryComputeLength returns false

        using XmlContent genContent = XmlContent.Create(sample, HttpXmlTestContext.Default);
        (genContent.Headers.ContentType?.MediaType).ShouldBe("application/xml");
        (genContent.Headers.ContentType?.CharSet).ShouldBe("utf-8");

        byte[] reflBytes = await reflContent.ReadAsByteArrayAsync();
        byte[] genBytes = await genContent.ReadAsByteArrayAsync();
        reflBytes.ShouldBe(Serializer.SerializeToUtf8Bytes(sample));
        genBytes.ShouldBe(reflBytes);

        // Synchronous CopyTo path
        using var syncMs = new MemoryStream();
        reflContent.CopyTo(syncMs, context: null, CancellationToken.None);
        syncMs.ToArray().ShouldBe(reflBytes);
    }

    [Test]
    public async Task XmlContent_supports_custom_media_type_and_utf16_and_iso8859_1_charsets()
    {
        HttpOrderDto sample = CreateSample(1);
        sample.Customer = "Café";

        // UTF-16LE with custom media type
        var utf16MediaType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-16" };
        using XmlContent utf16Content = XmlContent.Create(sample, utf16MediaType);
        byte[] utf16Bytes = await utf16Content.ReadAsByteArrayAsync();
        (utf16Bytes.Length >= 2 && utf16Bytes[0] == 0xFF && utf16Bytes[1] == 0xFE).ShouldBeTrue(); // UTF-16LE BOM

        HttpOrderDto? fromUtf16 = await utf16Content.ReadFromXmlAsync<HttpOrderDto>();
        fromUtf16.ShouldNotBeNull();
        fromUtf16.Customer.ShouldBe("Café");

        // ISO-8859-1
        var latin1MediaType = new MediaTypeHeaderValue("application/vnd.stx+xml") { CharSet = "iso-8859-1" };
        using XmlContent latin1Content = XmlContent.Create(sample, latin1MediaType);
        HttpOrderDto? fromLatin1 = await latin1Content.ReadFromXmlAsync<HttpOrderDto>();
        fromLatin1.ShouldNotBeNull();
        fromLatin1.Customer.ShouldBe("Café");
        (latin1Content.Headers.ContentType?.MediaType).ShouldBe("application/vnd.stx+xml");
    }

    [Test]
    public async Task XmlContent_validates_type_assignability_and_invalid_charset()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlContent.Create("x", (Type)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlContent.Create("not-an-order", typeof(HttpOrderDto)));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => XmlContent.Create(CreateSample(), (XmlSerializerContext)null!));

        using var badCharsetContent = new ByteArrayContent("<HttpOrder xmlns=\"urn:stx:http:v1\" id=\"1\" />"u8.ToArray());
        badCharsetContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "definitely-not-a-charset" };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(async () =>
            await badCharsetContent.ReadFromXmlAsync<HttpOrderDto>());
    }

    [Test]
    public async Task HttpContent_ReadFromXmlAsync_handles_reflection_sourcegen_untyped_and_malformed_xml()
    {
        HttpOrderDto sample = CreateSample(2);
        byte[] utf8 = Serializer.SerializeToUtf8Bytes(sample);

        using var content1 = new ByteArrayContent(utf8);
        content1.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        HttpOrderDto? r1 = await content1.ReadFromXmlAsync<HttpOrderDto>();
        AssertOrderEqual(sample, r1);

        using var content2 = new ByteArrayContent(utf8);
        object? r2 = await content2.ReadFromXmlAsync(typeof(HttpOrderDto), HttpXmlTestContext.Default);
        AssertOrderEqual(sample, r2.ShouldBeOfType<HttpOrderDto>());

        using var content3 = new ByteArrayContent(utf8);
        HttpOrderDto? r3 = await content3.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
        AssertOrderEqual(sample, r3);

        using var badContent = new ByteArrayContent("<broken>"u8.ToArray());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await badContent.ReadFromXmlAsync<HttpOrderDto>());
    }

    [Test]
    public async Task HttpClient_GetFromXmlAsAsyncEnumerable_streams_items_and_disposes_response()
    {
        const string xml = "<List><Item>10</Item><Item>20</Item><Item>30</Item></List>";
        var trackedStream = new TrackingMemoryStream(Encoding.UTF8.GetBytes(xml));

        using var handler = new DelegateHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(trackedStream),
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            return Task.FromResult(resp);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

        var received = new List<int>();
        await foreach (int item in client.GetFromXmlAsAsyncEnumerable<int>("/items"))
        {
            received.Add(item);
        }

        received.ShouldBe([10, 20, 30]);
        trackedStream.IsDisposed.ShouldBeTrue();
    }

    [Test]
    public async Task HttpClient_extensions_propagate_non_2xx_errors_and_dispose_response()
    {
        var trackedStream = new TrackingMemoryStream("<Error>boom</Error>"u8.ToArray());
        using var handler = new DelegateHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StreamContent(trackedStream),
            };
            return Task.FromResult(resp);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

        await ShouldlyTestExtensions.ShouldThrowExactAsync<HttpRequestException>(async () =>
            await client.GetFromXmlAsync<HttpOrderDto>("/fail"));
        trackedStream.IsDisposed.ShouldBeTrue();
    }

    [Test]
    public async Task XmlContent_supports_custom_media_type_utf16be_quoted_charset_and_does_not_mutate_caller_header()
    {
        HttpOrderDto sample = CreateSample(1);
        sample.Customer = "Café";

        // Caller's MediaTypeHeaderValue must not be mutated
        var callerMediaType = new MediaTypeHeaderValue("text/xml") { CharSet = "utf-16be" };
        using XmlContent utf16BeContent = XmlContent.Create(sample, callerMediaType);
        callerMediaType.CharSet = "us-ascii";
        (utf16BeContent.Headers.ContentType?.CharSet).ShouldBe("utf-16be");

        byte[] utf16BeBytes = await utf16BeContent.ReadAsByteArrayAsync();
        utf16BeBytes.ShouldBe(Encoding.BigEndianUnicode.GetBytes(Serializer.Serialize(sample)));

        HttpOrderDto? fromUtf16Be = await utf16BeContent.ReadFromXmlAsync<HttpOrderDto>();
        fromUtf16Be.ShouldNotBeNull();
        fromUtf16Be.Customer.ShouldBe("Café");

        // Quoted charset="utf-8"
        byte[] utf8Bytes = Serializer.SerializeToUtf8Bytes(sample);
        using var quotedContent = new ByteArrayContent(utf8Bytes);
        quotedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "\"utf-8\"" };
        HttpOrderDto? fromQuoted = await quotedContent.ReadFromXmlAsync<HttpOrderDto>();
        fromQuoted.ShouldNotBeNull();
        fromQuoted.Customer.ShouldBe("Café");

        // Strict lossy charset rejection on XmlContent (unrepresentable non-ASCII char under us-ascii)
        using XmlContent asciiContent = XmlContent.Create(sample, new MediaTypeHeaderValue("application/xml") { CharSet = "us-ascii" });
        await ShouldlyTestExtensions.ShouldThrowExactAsync<EncoderFallbackException>(async () => await asciiContent.ReadAsByteArrayAsync());
    }
    [TestCase("utf-16",1200,true)]
    [TestCase("\"UtF-16\"",1200,true)]
    [TestCase("utf-16le",1200,false)]
    [TestCase("\"UTF-16Le\"",1200,false)]
    [TestCase("utf-16be",1201,false)]
    [TestCase("\"uTf-16BE\"",1201,false)]
    [TestCase("\"uTf-8\"",65001,false)]
    public async Task XmlContent_writes_exact_bytes_for_each_utf_charset(string charset, int codePage, bool includeBom)
    {
        HttpOrderDto sample = CreateSample(1);
        sample.Customer = "Café🚀";
        string xml = Serializer.Serialize(sample);
        xml.ShouldStartWith("<HttpOrder",Case.Sensitive);
        xml.ShouldContain(sample.Customer,Case.Sensitive);
        byte[] body = Encoding.GetEncoding(codePage).GetBytes(xml);
        byte[] expected = includeBom ? [0xFF, 0xFE, .. body] : body;
        var mediaType = new MediaTypeHeaderValue("text/xml") { CharSet = charset };
        mediaType.Parameters.Add(new NameValueHeaderValue("version", "1"));
        string original = mediaType.ToString();

        foreach (bool generated in new[] { false, true })
        {
            using XmlContent content = generated
                ? XmlContent.Create(sample, HttpXmlTestContext.Default, mediaType)
                : XmlContent.Create(sample, mediaType);
            content.Headers.ContentType.ShouldNotBeSameAs(mediaType);
            using var sync = new MemoryStream();
            content.CopyTo(sync, context: null, CancellationToken.None);
            sync.ToArray().ShouldBe(expected);
            using var asyncSink = new MemoryStream();
            await content.CopyToAsync(asyncSink);
            asyncSink.ToArray().ShouldBe(expected);
            (content.Headers.ContentType?.ToString()).ShouldBe(original);
            mediaType.ToString().ShouldBe(original);
        }
    }

    // A fixed legacy body independent of the HTTP writer and serializer.
    private const string Utf16ReadDocument = "<HttpOrder xmlns=\"urn:stx:http:v1\" id=\"1\"><Customer>Café🚀</Customer></HttpOrder>";
    [TestCase("utf-16",true,true)]
    [TestCase("utf-16",false,true)]
    [TestCase("utf-16",false,false)]
    [TestCase("utf-16le",false,false)]
    [TestCase("utf-16le",false,true)]
    [TestCase("utf-16be",true,false)]
    [TestCase("utf-16be",true,true)]
    public async Task Utf16_reads_use_the_declared_or_bom_byte_order(string charset, bool bigEndian, bool includeBom)
    {
        byte[] body = (bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes(Utf16ReadDocument);
        byte[] bom = bigEndian ? [0xFE, 0xFF] : [0xFF, 0xFE];
        using var content = new ByteArrayContent(includeBom ? [.. bom, .. body] : body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = charset };

        var result = await content.ReadFromXmlAsync<HttpOrderDto>();
        (result?.Customer).ShouldBe("Café🚀");
    }

    [Test]
    public async Task Generic_utf16_without_a_bom_assumes_little_endian()
    {
        using var content = new ByteArrayContent(Encoding.BigEndianUnicode.GetBytes(Utf16ReadDocument));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-16" };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
    }
    [TestCase("utf-16le",true)]
    [TestCase("utf-16be",false)]
    public async Task Utf16_reads_reject_conflicting_bom(string charset, bool bigEndian)
    {
        using var content = new ByteArrayContent(new UnicodeEncoding(bigEndian, byteOrderMark: true).GetPreamble());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = charset };

        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => content.ReadFromXmlAsync<HttpOrderDto>());
        error.Message.ShouldContain("BOM conflicts",Case.Sensitive);
    }

    [Test]
    public async Task I01_ReadFromXmlAsync_AllFourContiguousReadOverloads_SucceedWithClearOnReturn()
    {
        byte[] payload = XmlSerializer.SerializeToUtf8Bytes(CreateSample(), HttpXmlTestContext.Default);

        HttpContent MakeContent()
        {
            var c = new ByteArrayContent(payload);
            c.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            return c;
        }

        using (HttpContent c1 = MakeContent())
            ((await c1.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default))?.Id).ShouldBe(CreateSample().Id);
        using (HttpContent c2 = MakeContent())
            (((HttpOrderDto?)await c2.ReadFromXmlAsync(typeof(HttpOrderDto), HttpXmlTestContext.Default))?.Id).ShouldBe(CreateSample().Id);
        using (HttpContent c3 = MakeContent())
            ((await c3.ReadFromXmlAsync<HttpOrderDto>())?.Id).ShouldBe(CreateSample().Id);
        using (HttpContent c4 = MakeContent())
            (((HttpOrderDto?)await c4.ReadFromXmlAsync(typeof(HttpOrderDto)))?.Id).ShouldBe(CreateSample().Id);
    }

    [Test]
    public async Task XmlContent_and_HttpClient_extensions_support_application_fhir_xml()
    {
        var sample = new HttpOrderDto { Id = "FHIR-1", Customer = "Synthetic Directory Clinic", Total = 12.5m };
        var fhirMediaType = new MediaTypeHeaderValue("application/fhir+xml") { CharSet = "utf-8" };

        string? capturedContentType = null;
        string? capturedAccept = null;
        using var handler = new DelegateHandler(async (req, ct) =>
        {
            capturedContentType = req.Content?.Headers.ContentType?.ToString();
            capturedAccept = req.Headers.Accept.ToString();
            byte[] payload = req.Content is not null
                ? await req.Content.ReadAsByteArrayAsync(ct)
                : Serializer.SerializeToUtf8Bytes(sample, HttpXmlTestContext.Default);
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/fhir+xml") { CharSet = "utf-8" };
            return resp;
        });

        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/fhir+xml"));

        // POST with XmlContent(..., application/fhir+xml) + ReadFromXmlAsync
        using XmlContent content = XmlContent.Create(sample, HttpXmlTestContext.Default, fhirMediaType);
        using HttpResponseMessage postResp = await client.PostAsync("/fhir/Bundle", content);
        capturedContentType.ShouldBe("application/fhir+xml; charset=utf-8");
        capturedAccept!.ShouldContain("application/fhir+xml",Case.Sensitive);
        HttpOrderDto? echoed = await postResp.Content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
        echoed.ShouldNotBeNull();
        echoed.Id.ShouldBe(sample.Id);
        echoed.Customer.ShouldBe(sample.Customer);

        // GET with GetFromXmlAsync receiving application/fhir+xml
        HttpOrderDto? fetched = await client.GetFromXmlAsync<HttpOrderDto>("/fhir/Organization", HttpXmlTestContext.Default);
        fetched.ShouldNotBeNull();
        fetched.Id.ShouldBe(sample.Id);
    }

    [Test]
    public async Task ReadFromXmlAsync_contiguous_ContentLength_fast_path_handles_bom_and_mismatched_length_fallback()
    {
        HttpOrderDto sample = CreateSample(3);
        byte[] utf8 = Serializer.SerializeToUtf8Bytes(sample, HttpXmlTestContext.Default);

        // 1. Known Content-Length <= 128 KiB (hits contiguous rented fast path for both generic and untyped overloads)
        using var fixedContent = new ByteArrayContent(utf8);
        fixedContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        HttpOrderDto? r1 = await fixedContent.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
        AssertOrderEqual(sample, r1);
        using var fixedContent2 = new ByteArrayContent(utf8);
        fixedContent2.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        object? r2 = await fixedContent2.ReadFromXmlAsync(typeof(HttpOrderDto), HttpXmlTestContext.Default);
        AssertOrderEqual(sample, r2.ShouldBeOfType<HttpOrderDto>());

        // 2. UTF-16LE BOM without explicit charset header must fall back cleanly instead of failing UTF-8 span parse
        byte[] utf16WithBom = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Serializer.Serialize(sample))];
        using var bomContent = new ByteArrayContent(utf16WithBom);
        bomContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        HttpOrderDto? rBom = await bomContent.ReadFromXmlAsync<HttpOrderDto>();
        AssertOrderEqual(sample, rBom);

        // 3. Under-reported Content-Length header must fall back cleanly via PrefixedReadStream without truncation
        using var underReported = new UnderReportedLengthContent(utf8, reportedLength: 16);
        HttpOrderDto? rUnder = await underReported.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
        AssertOrderEqual(sample, rUnder);

        // 4. Async security/contract parity: AllowDtd=true must still throw NotSupportedException on Content-Length <= 128 KiB
        using var dtdContent = new ByteArrayContent(utf8);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(() =>
            dtdContent.ReadFromXmlAsync<HttpOrderDto>(new XmlSerializerOptions { AllowDtd = true }));

        // 5. Payload exceeding MaxCharactersInDocument falls back to streaming and rejects cleanly
        using var overQuotaContent = new ByteArrayContent(utf8);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() =>
            overQuotaContent.ReadFromXmlAsync<HttpOrderDto>(new XmlSerializerOptions { MaxCharactersInDocument = 32 }));

        // 6. Canceled token is honored on contiguous Content-Length path
        using var canceledContent = new ByteArrayContent(utf8);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(() =>
            canceledContent.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default, cts.Token));
    }

    [Test]
    public async Task ReadFromXmlAsync_rejects_unpaired_utf16_surrogate_and_disposes_stream_on_failure()
    {
        // UTF-16LE BOM + unpaired high surrogate 0xD800
        byte[] badUtf16 = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<HttpOrder xmlns=\"urn:stx:http:v1\" id=\"1\"><Customer>"), 0x00, 0xD8, .. Encoding.Unicode.GetBytes("</Customer></HttpOrder>")];
        var badUtf16Stream = new TrackingMemoryStream(badUtf16);
        using var badUtf16Content = new StreamContent(badUtf16Stream);
        badUtf16Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-16" };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(async () =>
            await badUtf16Content.ReadFromXmlAsync<HttpOrderDto>());
        badUtf16Stream.IsDisposed.ShouldBeTrue();

        // Malformed UTF-8 XML still disposes stream
        var badXmlStream = new TrackingMemoryStream("<broken"u8.ToArray());
        using var badXmlContent = new StreamContent(badXmlStream);
        badXmlContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await badXmlContent.ReadFromXmlAsync<HttpOrderDto>());
        badXmlStream.IsDisposed.ShouldBeTrue();
    }

    [Test]
    public async Task AsyncEnumerable_validates_null_eagerly_defers_send_and_disposes_on_early_break_and_cancellation()
    {
        // Eager null check before enumeration starts
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => ((HttpContent)null!).ReadFromXmlAsAsyncEnumerable<int>());

        int sendCount = 0;
        TrackingMemoryStream? lastStream = null;
        using var handler = new DelegateHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            sendCount++;
            lastStream = new TrackingMemoryStream(Encoding.UTF8.GetBytes("<List><Item>1</Item><Item>2</Item><Item>3</Item></List>"));
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(lastStream) };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            return Task.FromResult(resp);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

        // Creating the enumerable must NOT send the HTTP request eagerly
        IAsyncEnumerable<int> deferred = client.GetFromXmlAsAsyncEnumerable<int>("/deferred");
        sendCount.ShouldBe(0);

        // Early break disposes response & stream
        await foreach (int value in deferred)
        {
            value.ShouldBe(1);
            break;
        }

        sendCount.ShouldBe(1);
        lastStream.ShouldNotBeNull();
        lastStream.IsDisposed.ShouldBeTrue();

        // .WithCancellation(ct) cancels the deferred send
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (int _ in client.GetFromXmlAsAsyncEnumerable<int>("/cancelled").WithCancellation(cts.Token))
            {
            }
        });
        sendCount.ShouldBe(1);
    }

    [Test]
    public async Task Context_overloads_support_synchronous_non_utf8_XmlContent_and_AsyncEnumerable_reads()
    {
        HttpOrderDto sample1 = CreateSample(1);
        HttpOrderDto sample2 = new() { Id = "ORD-2", Customer = "Clinic Two", Total = 99.5m };

        // 1. Synchronous XmlContent.SerializeToStream with context + non-UTF-8 charset (UTF-16)
        var utf16MediaType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-16" };
        using XmlContent utf16Content = XmlContent.Create(sample1, HttpXmlTestContext.Default, utf16MediaType);
        using var syncSink = new MemoryStream();
        utf16Content.CopyTo(syncSink, context: null, CancellationToken.None);
        syncSink.Position = 0;
        using var decodedContent = new StreamContent(syncSink);
        decodedContent.Headers.ContentType = utf16MediaType;
        HttpOrderDto? decoded = await decodedContent.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default);
        AssertOrderEqual(sample1, decoded);

        // 2. Context-backed ReadFromXmlAsAsyncEnumerable and GetFromXmlAsAsyncEnumerable (string & Uri)
        string xmlList = "<List>"
            + Serializer.Serialize(sample1, new XmlRootOverride("Item", string.Empty), HttpXmlTestContext.Default.Options)
            + Serializer.Serialize(sample2, new XmlRootOverride("Item", string.Empty), HttpXmlTestContext.Default.Options)
            + "</List>";
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xmlList);

        using var listContent = new ByteArrayContent(xmlBytes);
        listContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
        var fromContent = new List<HttpOrderDto?>();
        await foreach (HttpOrderDto? item in listContent.ReadFromXmlAsAsyncEnumerable<HttpOrderDto>(HttpXmlTestContext.Default))
        {
            fromContent.Add(item);
        }
        fromContent.Count.ShouldBe(2);
        AssertOrderEqual(sample1, fromContent[0]);
        AssertOrderEqual(sample2, fromContent[1]);

        using var handler = new DelegateHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(xmlBytes) };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            return Task.FromResult(resp);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

        var fromStringUri = new List<HttpOrderDto?>();
        await foreach (HttpOrderDto? item in client.GetFromXmlAsAsyncEnumerable<HttpOrderDto>("/orders", HttpXmlTestContext.Default))
        {
            fromStringUri.Add(item);
        }
        fromStringUri.Count.ShouldBe(2);
        AssertOrderEqual(sample2, fromStringUri[1]);

        var fromUri = new List<HttpOrderDto?>();
        await foreach (HttpOrderDto? item in client.GetFromXmlAsAsyncEnumerable<HttpOrderDto>(new Uri("/orders", UriKind.Relative), HttpXmlTestContext.Default))
        {
            fromUri.Add(item);
        }
        fromUri.Count.ShouldBe(2);
        AssertOrderEqual(sample1, fromUri[0]);

        Assert.Throws<ArgumentNullException>(() => ((HttpContent)null!).ReadFromXmlAsAsyncEnumerable<HttpOrderDto>(HttpXmlTestContext.Default));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => listContent.ReadFromXmlAsAsyncEnumerable<HttpOrderDto>((XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => client.GetFromXmlAsAsyncEnumerable<HttpOrderDto>("/orders", (XmlSerializerContext)null!));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(() => client.GetFromXmlAsAsyncEnumerable<HttpOrderDto>(new Uri("/orders", UriKind.Relative), (XmlSerializerContext)null!));
    }

    [Test]
    public async Task HttpClient_extensions_honor_cancellation_before_sending()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        using var handler = new DelegateHandler((_, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://localhost") };

        await Should.ThrowAsync<OperationCanceledException>(async () =>
            await client.PostAsXmlAsync("/cancel", CreateSample(1), cancellationToken: cts.Token));
    }
    [TestCase(false,4)]
    [TestCase(true,4)]
    [TestCase(true,7000)] // >1 MiB end-to-end streaming over real Kestrel (AllowSynchronousIO = false)
    public async Task HttpClient_verbs_round_trip_against_live_kestrel_aspnetcore_server(bool useSourceGen, int lineCount)
    {
        await using WebApplication app = await StartKestrelServerAsync(useSourceGen);
        string baseUrl = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

        using var client = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(60) };
        HttpOrderDto payload = CreateSample(lineCount);

        // 1. POST
        using HttpResponseMessage postResp = useSourceGen
            ? await client.PostAsXmlAsync("/api/http-orders/echo", payload, HttpXmlTestContext.Default)
            : await client.PostAsXmlAsync("/api/http-orders/echo", payload);
        postResp.EnsureSuccessStatusCode();
        HttpOrderDto? postEcho = useSourceGen
            ? await postResp.Content.ReadFromXmlAsync<HttpOrderDto>(HttpXmlTestContext.Default)
            : await postResp.Content.ReadFromXmlAsync<HttpOrderDto>();
        AssertOrderEqual(payload, postEcho);

        // 2. PUT (Uri overload)
        using HttpResponseMessage putResp = useSourceGen
            ? await client.PutAsXmlAsync(new Uri("/api/http-orders/put", UriKind.Relative), payload, HttpXmlTestContext.Default)
            : await client.PutAsXmlAsync(new Uri("/api/http-orders/put", UriKind.Relative), payload);
        putResp.EnsureSuccessStatusCode();
        HttpOrderDto? putEcho = await putResp.Content.ReadFromXmlAsync<HttpOrderDto>();
        AssertOrderEqual(payload, putEcho);

        // 3. PATCH
        using HttpResponseMessage patchResp = useSourceGen
            ? await client.PatchAsXmlAsync("/api/http-orders/patch", payload, HttpXmlTestContext.Default)
            : await client.PatchAsXmlAsync("/api/http-orders/patch", payload);
        patchResp.EnsureSuccessStatusCode();
        HttpOrderDto? patchEcho = await patchResp.Content.ReadFromXmlAsync<HttpOrderDto>();
        AssertOrderEqual(payload, patchEcho);

        // 4. GET
        HttpOrderDto? got = useSourceGen
            ? await client.GetFromXmlAsync<HttpOrderDto>("/api/http-orders/sample", HttpXmlTestContext.Default)
            : await client.GetFromXmlAsync<HttpOrderDto>("/api/http-orders/sample");
        got.ShouldNotBeNull();
        got.Id.ShouldBe("GET-1");

        // 5. DELETE
        HttpOrderDto? deleted = useSourceGen
            ? await client.DeleteFromXmlAsync<HttpOrderDto>("/api/http-orders/42", HttpXmlTestContext.Default)
            : await client.DeleteFromXmlAsync<HttpOrderDto>("/api/http-orders/42");
        deleted.ShouldNotBeNull();
        deleted.Id.ShouldBe("DEL-42");
    }

    private static async Task<WebApplication> StartKestrelServerAsync(bool useSourceGen)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options =>
        {
            options.AllowSynchronousIO = false;
            options.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            options.Listen(IPAddress.Loopback, 0);
        });

        IMvcBuilder mvc = builder.Services.AddControllers()
            .AddApplicationPart(typeof(HttpOrdersController).Assembly);
        if (useSourceGen)
        {
            mvc.AddCoreXmlFormatters(HttpXmlTestContext.Default);
        }
        else
        {
            mvc.AddCoreXmlFormatters();
        }

        WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static void AssertOrderEqual(HttpOrderDto expected, HttpOrderDto? actual)
    {
        actual.ShouldNotBeNull();
        actual.Id.ShouldBe(expected.Id);
        actual.Customer.ShouldBe(expected.Customer);
        actual.Total.ShouldBe(expected.Total);
        actual.Lines.Count.ShouldBe(expected.Lines.Count);
        for (int i = 0; i < expected.Lines.Count; i++)
        {
            actual.Lines[i].Sequence.ShouldBe(expected.Lines[i].Sequence);
            actual.Lines[i].Sku.ShouldBe(expected.Lines[i].Sku);
            actual.Lines[i].Price.ShouldBe(expected.Lines[i].Price);
        }
    }

    private sealed class DelegateHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public DelegateHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
            => _handler = (req, _) => handler(req);

        public DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
            => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    private sealed class TrackingMemoryStream(byte[] buffer) : MemoryStream(buffer)
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class UnderReportedLengthContent(byte[] data, long reportedLength) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            stream.WriteAsync(data, 0, data.Length);

        protected override bool TryComputeLength(out long length)
        {
            length = reportedLength;
            return true;
        }
    }
}

[ApiController]
[Route("api/http-orders")]
public sealed class HttpOrdersController : ControllerBase
{
    [HttpPost("echo")]
    [Consumes("application/xml")]
    [Produces("application/xml")]
    public ActionResult<HttpOrderDto> Echo([FromBody] HttpOrderDto order) => Ok(order);

    [HttpPut("put")]
    [Consumes("application/xml")]
    [Produces("application/xml")]
    public ActionResult<HttpOrderDto> Put([FromBody] HttpOrderDto order) => Ok(order);

    [HttpPatch("patch")]
    [Consumes("application/xml")]
    [Produces("application/xml")]
    public ActionResult<HttpOrderDto> Patch([FromBody] HttpOrderDto order) => Ok(order);

    [HttpGet("sample")]
    [Produces("application/xml")]
    public ActionResult<HttpOrderDto> GetSample() => Ok(new HttpOrderDto { Id = "GET-1", Customer = "Sample", Total = 1m });

    [HttpDelete("{id}")]
    [Produces("application/xml")]
    public ActionResult<HttpOrderDto> Delete(string id) => Ok(new HttpOrderDto { Id = $"DEL-{id}", Customer = "Deleted", Total = 0m });
}
