using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Xml;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Healthcare.Contracts.Fhir;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

[ApiController]
[Route("fhir")]
public sealed class FhirDirectoryTestController : ControllerBase
{
    private static readonly FhirBundle s_bundle50 = FhirDirectoryFixtures.CreateDirectoryBundle(50);
    private static readonly FhirBundle s_bundle500 = FhirDirectoryFixtures.CreateDirectoryBundle(500);

    [HttpGet("Organization")]
    [Produces(FhirNamespaces.FhirXmlMediaType, "application/xml")]
    public ActionResult<FhirBundle> SearchOrganizations([FromQuery(Name = "_count")] int count = 50) =>
        count == 500 ? Ok(s_bundle500) : Ok(s_bundle50);

    [HttpPost("Bundle")]
    [Consumes(FhirNamespaces.FhirXmlMediaType, "application/xml")]
    [Produces(FhirNamespaces.FhirXmlMediaType, "application/xml")]
    public ActionResult<FhirBundle> IngestBundle([FromBody] FhirBundle bundle) =>
        bundle.Entries is { Count: > 0 } ? Ok(bundle) : BadRequest("Missing FHIR Bundle entries.");
}

public sealed partial class FhirDirectoryHealthcareTests
{
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public async Task Single_FhirOrganization_and_FhirEndpoint_round_trip_and_match_native_BCL()
    {
        var org = FhirDirectoryFixtures.CreateOrganization(0);
        await VerifyFullParityAsync(org, (expected, actual) =>
        {
            Assert.Equal(expected.Id!.Value, actual.Id!.Value);
            Assert.Equal(expected.Name!.Value, actual.Name!.Value);
            Assert.True(actual.Active!.Value);
            Assert.Equal(expected.Contained![0].Location!.Position!.Latitude!.Value,
                actual.Contained![0].Location!.Position!.Latitude!.Value);
            Assert.Equal(expected.Extensions![0].ValueCoding!.Code!.Value,
                actual.Extensions![0].ValueCoding!.Code!.Value);
            Assert.Equal(3, actual.Identifiers!.Count);
            Assert.Equal("1234567893", actual.Identifiers.Single(x => x.System?.Value is FhirNamespaces.UsNpi).Value!.Value);
        });

        var ep = FhirDirectoryFixtures.CreateEndpoint(0);
        await VerifyFullParityAsync(ep, (expected, actual) =>
        {
            Assert.Equal(expected.Id!.Value, actual.Id!.Value);
            Assert.Equal(expected.Status!.Value, actual.Status!.Value);
            Assert.Equal(expected.ConnectionType!.Code!.Value, actual.ConnectionType!.Code!.Value);
            Assert.Equal(expected.Address!.Value, actual.Address!.Value);
            Assert.Equal(2, actual.PayloadMimeTypes!.Count);
        });
    }

    [Theory]
    [InlineData(50, 75_000)]       // paged search Bundle
    [InlineData(500, 750_000)]     // large search Bundle
    [InlineData(5_000, 7_500_000)] // full directory snapshot Bundle
    public async Task FhirBundle_directory_tiers_round_trip_and_match_native_BCL(int entryCount, int minExpectedBytes)
    {
        var bundle = FhirDirectoryFixtures.CreateDirectoryBundle(entryCount);
        byte[] bytes = StxSerializer.SerializeToUtf8Bytes(bundle, FhirDirectoryXmlContext.Default);
        Assert.True(bytes.Length >= minExpectedBytes, $"Expected >= {minExpectedBytes:N0} B FHIR Bundle, got {bytes.Length:N0} B.");

        // For 50 and 500 entries, verify full XNode.DeepEquals against native BCL + PipeReader/PipeWriter + SourceGen fast path.
        // For the 5,000-entry snapshot, verify full STX Reflection, SourceGen fast-path, PipeWriter/PipeReader, and BCL deserialize parity
        // without constructing two XDocument DOM trees in memory.
        if (entryCount <= 500)
        {
            await VerifyFullParityAsync(bundle, AssertBundleEqual);
            return;
        }

        byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(bundle, s_stxOptions);
        Assert.Equal(reflBytes, bytes);
        Assert.True(FhirDirectoryXmlContext.Default.TrySerialize(typeof(FhirBundle), bundle, out byte[]? fastBytes));
        Assert.Equal(bytes, fastBytes);
        Assert.True(FhirDirectoryXmlContext.Default.TryDeserialize(typeof(FhirBundle), bytes, out object? fastObj));
        AssertBundleEqual(bundle, Assert.IsType<FhirBundle>(fastObj));

        // PipeWriter + chunked PipeReader on FHIR snapshot
        var writePipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            Exception? err = null;
            try { await StxSerializer.SerializeAsync(writePipe.Writer, bundle, s_stxOptions); }
            catch (Exception ex) { err = ex; throw; }
            finally { await writePipe.Writer.CompleteAsync(err); }
        });
        using var pipeOut = new MemoryStream(bytes.Length);
        await writePipe.Reader.CopyToAsync(pipeOut);
        await writePipe.Reader.CompleteAsync();
        await writeTask;
        Assert.Equal(bytes, pipeOut.ToArray());

        // Chunked PipeReader on FHIR snapshot
        var readPipe = new Pipe();
        Task feedTask = Task.Run(async () =>
        {
            Exception? err = null;
            try
            {
                const int chunkSize = 65_536;
                for (int offset = 0; offset < bytes.Length; offset += chunkSize)
                {
                    int len = Math.Min(chunkSize, bytes.Length - offset);
                    await readPipe.Writer.WriteAsync(bytes.AsMemory(offset, len));
                }
            }
            catch (Exception ex) { err = ex; throw; }
            finally { await readPipe.Writer.CompleteAsync(err); }
        });
        FhirBundle? streamed = await StxSerializer.DeserializeAsync<FhirBundle>(readPipe.Reader, s_stxOptions);
        await readPipe.Reader.CompleteAsync();
        await feedTask;
        AssertBundleEqual(bundle, streamed!);

        // Native BCL can read the 5,000-entry STX Bundle too
        var bcl = new BclSerializer(typeof(FhirBundle));
        using var bclMs = new MemoryStream(bytes, writable: false);
        AssertBundleEqual(bundle, (FhirBundle)bcl.Deserialize(bclMs)!);
    }

    [Theory]
    [InlineData("native")]
    [InlineData("stx-reflection")]
    [InlineData("stx-sourcegen")]
    public async Task AspNetCore_and_HttpClient_negotiate_application_fhir_xml_across_all_modes(string mode)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k =>
        {
            k.AllowSynchronousIO = false;
            k.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            k.Listen(IPAddress.Loopback, 0);
        });

        IMvcCoreBuilder mvc = builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(FhirDirectoryTestController).Assembly);
        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                builder.Services.Configure<MvcOptions>(o =>
                {
                    foreach (var f in o.InputFormatters.OfType<XmlSerializerInputFormatter>())
                        f.SupportedMediaTypes.Add(FhirNamespaces.FhirXmlMediaType);
                    foreach (var f in o.OutputFormatters.OfType<XmlSerializerOutputFormatter>())
                        f.SupportedMediaTypes.Add(FhirNamespaces.FhirXmlMediaType);
                });
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(FhirDirectoryXmlContext.Default);
                break;
        }

        await using WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue(FhirNamespaces.FhirXmlMediaType));

        // 1. GET /fhir/Organization?_include=Organization:endpoint&_count=50 via ReadFromXmlAsync
        using HttpResponseMessage getResp = await client.GetAsync("fhir/Organization?_include=Organization:endpoint&_count=50");
        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
        Assert.Equal(FhirNamespaces.FhirXmlMediaType, getResp.Content.Headers.ContentType?.MediaType);
        if (CaptureDirectory is not null) Capture(mode, "get", await getResp.Content.ReadAsByteArrayAsync());
        var fetched = await getResp.Content.ReadFromXmlAsync<FhirBundle>(FhirDirectoryXmlContext.Default);
        Assert.NotNull(fetched);
        Assert.Equal(50, fetched.Entries!.Count);
        Assert.Equal(25, fetched.Total!.Value);
        Assert.Equal("include", fetched.Entries[1].Search!.Mode!.Value);
        Assert.Equal("searchset", fetched.Type!.Value);

        // 2. GetFromXmlAsync<FhirBundle> convenience extension on 500-entry directory bundle
        FhirBundle? fetched500 = await client.GetFromXmlAsync<FhirBundle>("fhir/Organization?_include=Organization:endpoint&_count=500", FhirDirectoryXmlContext.Default);
        Assert.NotNull(fetched500);
        Assert.Equal(500, fetched500.Entries!.Count);
        Assert.Equal(250, fetched500.Total!.Value);

        // 3. POST /fhir/Bundle with Content-Type: application/fhir+xml; charset=utf-8 via XmlContent
        var fhirMediaType = new MediaTypeHeaderValue(FhirNamespaces.FhirXmlMediaType) { CharSet = "utf-8" };
        using XmlContent content = XmlContent.Create(fetched, FhirDirectoryXmlContext.Default, fhirMediaType);
        using HttpResponseMessage postResp = await client.PostAsync("fhir/Bundle", content);
        Assert.Equal(HttpStatusCode.OK, postResp.StatusCode);
        Assert.Equal(FhirNamespaces.FhirXmlMediaType, postResp.Content.Headers.ContentType?.MediaType);
        if (CaptureDirectory is not null) Capture(mode, "post", await postResp.Content.ReadAsByteArrayAsync());
        var echoed = await postResp.Content.ReadFromXmlAsync<FhirBundle>(FhirDirectoryXmlContext.Default);
        AssertBundleEqual(fetched, echoed!);
    }

    private static void AssertBundleEqual(FhirBundle expected, FhirBundle actual)
    {
        Assert.Equal(expected.Id!.Value, actual.Id!.Value);
        Assert.Equal(expected.Total!.Value, actual.Total!.Value);
        Assert.Equal(actual.Entries!.Count / 2, actual.Total.Value);
        Assert.Equal("match", actual.Entries[0].Search!.Mode!.Value);
        Assert.Equal("include", actual.Entries[1].Search!.Mode!.Value);
        Assert.Equal(expected.Timestamp!.Value, actual.Timestamp!.Value);
        Assert.Equal(expected.Entries!.Count, actual.Entries!.Count);
        Assert.Equal(expected.Entries[0].Resource!.Organization!.Name!.Value, actual.Entries[0].Resource!.Organization!.Name!.Value);
        Assert.Equal(expected.Entries[1].Resource!.Endpoint!.Address!.Value, actual.Entries[1].Resource!.Endpoint!.Address!.Value);
        Assert.Equal(expected.Entries[^1].FullUrl!.Value, actual.Entries[^1].FullUrl!.Value);
    }

    private static async Task VerifyFullParityAsync<T>(T sample, Action<T, T> assertEqual) where T : class
    {
        var bcl = new BclSerializer(typeof(T));
        using var bclSw = new StringWriter();
        bcl.Serialize(bclSw, sample);
        var bclDoc = XDocument.Parse(bclSw.ToString());
        foreach (var attr in bclDoc.Root!.Attributes().Where(a => a.IsNamespaceDeclaration &&
            (string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
             string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema", StringComparison.Ordinal))).ToArray())
            attr.Remove();

        string reflXml = StxSerializer.Serialize(sample, s_stxOptions);
        byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(sample, s_stxOptions);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(reflBytes));
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(reflXml).Root), $"Reflection XML mismatch for {typeof(T).Name}");

        string sgXml = StxSerializer.Serialize(sample, FhirDirectoryXmlContext.Default);
        byte[] sgBytes = StxSerializer.SerializeToUtf8Bytes(sample, FhirDirectoryXmlContext.Default);
        Assert.Equal(reflXml, sgXml);
        Assert.Equal(reflBytes, sgBytes);

        Assert.True(FhirDirectoryXmlContext.Default.TrySerialize(typeof(T), sample, out byte[]? fastBytes),
            $"Expected {typeof(T).Name} to hit SourceGen fast write.");
        Assert.Equal(sgBytes, fastBytes);
        Assert.True(FhirDirectoryXmlContext.Default.TryDeserialize(typeof(T), sgBytes, out object? fastObj),
            $"Expected {typeof(T).Name} to hit SourceGen fast read.");
        assertEqual(sample, Assert.IsType<T>(fastObj));

        // PipeWriter + chunked PipeReader streaming
        var writePipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            Exception? err = null;
            try { await StxSerializer.SerializeAsync(writePipe.Writer, sample, s_stxOptions); }
            catch (Exception ex) { err = ex; throw; }
            finally { await writePipe.Writer.CompleteAsync(err); }
        });
        using var pipeOut = new MemoryStream();
        await writePipe.Reader.CopyToAsync(pipeOut);
        await writePipe.Reader.CompleteAsync();
        await writeTask;
        Assert.Equal(reflBytes, pipeOut.ToArray());

        var readPipe = new Pipe();
        Task feedTask = Task.Run(async () =>
        {
            Exception? err = null;
            try
            {
                const int chunkSize = 4096;
                for (int offset = 0; offset < reflBytes.Length; offset += chunkSize)
                {
                    int len = Math.Min(chunkSize, reflBytes.Length - offset);
                    await readPipe.Writer.WriteAsync(reflBytes.AsMemory(offset, len));
                }
            }
            catch (Exception ex) { err = ex; throw; }
            finally { await readPipe.Writer.CompleteAsync(err); }
        });
        var fromPipe = await StxSerializer.DeserializeAsync<T>(readPipe.Reader, s_stxOptions);
        await readPipe.Reader.CompleteAsync();
        await feedTask;
        assertEqual(sample, fromPipe!);

        using var ms = new MemoryStream(reflBytes, writable: false);
        assertEqual(sample, (await StxSerializer.DeserializeAsync<T>(ms, s_stxOptions))!);

        assertEqual(sample, StxSerializer.Deserialize<T>(reflXml, s_stxOptions)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(reflBytes.AsSpan(), s_stxOptions)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(sgBytes.AsSpan(), FhirDirectoryXmlContext.Default)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(bclSw.ToString(), s_stxOptions)!);

        using var stxSr = new StringReader(sgXml);
        assertEqual(sample, (T)bcl.Deserialize(stxSr)!);
    }
}
