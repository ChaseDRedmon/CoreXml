using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Integration.Tests;

[ApiController]
[Route("tefca")]
public sealed class TefcaRawXmlController : ControllerBase
{
    [HttpPost("iti55")]
    public ActionResult<Iti55PatientDiscoveryResponse> Iti55([FromBody] Iti55PatientDiscoveryRequest req)
    {
        var resp = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 1);
        resp.Acknowledgement!.TargetMessage!.Id = req.Id;
        return Ok(resp);
    }

    [HttpPost("iti38")]
    public ActionResult<Iti38AdhocQueryResponse> Iti38([FromBody] Iti38AdhocQueryRequest req)
    {
        int count = req.AdhocQuery?.Slots?.Count ?? 1;
        return Ok(TefcaSyntheticFixtures.CreateIti38Response(count));
    }

    [HttpPost("iti39")]
    public ActionResult<Iti39RetrieveDocumentSetResponse> Iti39([FromBody] Iti39RetrieveDocumentSetRequest req)
    {
        int docCount = Math.Max(1, req.DocumentRequests?.Count ?? 1);
        return Ok(TefcaSyntheticFixtures.CreateIti39Response(payloadSizeBytes: 30_000, documentCount: docCount));
    }

    [HttpPost("iti80")]
    public ActionResult<EbXmlRegistryResponse> Iti80([FromBody] Iti80ProvideAndRegisterDocumentSetRequest req)
    {
        if (req.Documents is null || req.Documents.Count == 0 || req.Documents[0].Content is null || req.Documents[0].Content!.Length == 0)
            return BadRequest("Missing synthetic document payload.");
        return Ok(TefcaSyntheticFixtures.CreateSuccessRegistryResponse());
    }
}

public sealed class TefcaHealthcareTests
{
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public async Task Iti55_request_and_response_round_trip_and_match_native_BCL()
    {
        var req = TefcaSyntheticFixtures.CreateIti55Request();
        var resp = TefcaSyntheticFixtures.CreateIti55Response(matchCount: 2);

        await VerifyFullParityAsync(req, (expected, actual) =>
        {
            Assert.Equal(expected.Id!.Extension, actual.Id!.Extension);
            Assert.Equal(expected.Sender!.Device!.AsAgent!.RepresentedOrganization!.Name, actual.Sender!.Device!.AsAgent!.RepresentedOrganization!.Name);
            Assert.Equal(expected.ControlActProcess!.QueryByParameter!.ParameterList!.LivingSubjectName!.Value!.Family,
                actual.ControlActProcess!.QueryByParameter!.ParameterList!.LivingSubjectName!.Value!.Family);
            Assert.Equal(expected.ControlActProcess!.QueryByParameter!.ParameterList!.LivingSubjectName!.Value!.Given!,
                actual.ControlActProcess!.QueryByParameter!.ParameterList!.LivingSubjectName!.Value!.Given!, StringComparer.Ordinal);
        }, expectSourceGenFastPath: true);

        await VerifyFullParityAsync(resp, (expected, actual) =>
        {
            Assert.Equal(expected.Id!.Extension, actual.Id!.Extension);
            Assert.Equal(2, actual.ControlActProcess!.Subjects!.Count);
            Assert.Equal(expected.ControlActProcess!.Subjects![1].RegistrationEvent!.Subject1!.Patient!.Ids![0].Extension,
                actual.ControlActProcess.Subjects[1].RegistrationEvent!.Subject1!.Patient!.Ids![0].Extension);
            Assert.Equal("OK", actual.ControlActProcess.QueryAck!.QueryResponseCode!.Code);
        }, expectSourceGenFastPath: true);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(50)]
    [InlineData(250)]
    public async Task Iti38_query_request_and_scaled_responses_round_trip_and_match_native_BCL(int entryCount)
    {
        if (entryCount == 10)
        {
            var req = TefcaSyntheticFixtures.CreateIti38Request();
            await VerifyFullParityAsync(req, (expected, actual) =>
            {
                Assert.True(actual.ResponseOption!.ReturnComposedObjects);
                Assert.Equal(expected.AdhocQuery!.Slots!.Count, actual.AdhocQuery!.Slots!.Count);
                Assert.Equal(expected.AdhocQuery.Slots[2].ValueList!.Values, actual.AdhocQuery.Slots[2].ValueList!.Values, StringComparer.Ordinal);
            }, expectSourceGenFastPath: true);
        }

        var resp = TefcaSyntheticFixtures.CreateIti38Response(entryCount);
        await VerifyFullParityAsync(resp, (expected, actual) =>
        {
            Assert.Equal(expected.Status, actual.Status);
            Assert.Equal(entryCount, actual.RegistryObjectList!.ExtrinsicObjects!.Count);
            Assert.Equal(expected.RegistryObjectList!.ExtrinsicObjects![^1].Id, actual.RegistryObjectList.ExtrinsicObjects[^1].Id);
            Assert.Equal(6, actual.RegistryObjectList.ExtrinsicObjects[^1].Slots!.Count);
            Assert.Equal(2, actual.RegistryObjectList.ExtrinsicObjects[^1].Classifications!.Count);
            Assert.Equal(2, actual.RegistryObjectList.ExtrinsicObjects[^1].ExternalIdentifiers!.Count);
        }, expectSourceGenFastPath: true);
    }

    [Theory]
    [InlineData(30_000)]
    [InlineData(250_000)]
    [InlineData(1_500_000)]
    public async Task Iti39_retrieve_request_and_base64_responses_round_trip_and_match_native_BCL(int payloadBytes)
    {
        if (payloadBytes == 30_000)
        {
            var req = TefcaSyntheticFixtures.CreateIti39Request(documentCount: 2);
            await VerifyFullParityAsync(req, (expected, actual) =>
            {
                Assert.Equal(2, actual.DocumentRequests!.Count);
                Assert.Equal(expected.DocumentRequests![1].DocumentUniqueId, actual.DocumentRequests[1].DocumentUniqueId);
            }, expectSourceGenFastPath: true);
        }

        var resp = TefcaSyntheticFixtures.CreateIti39Response(payloadBytes);
        await VerifyFullParityAsync(resp, (expected, actual) =>
        {
            Assert.Equal(expected.RegistryResponse!.Status, actual.RegistryResponse!.Status);
            var doc = Assert.Single(actual.DocumentResponses!);
            Assert.Equal(expected.DocumentResponses![0].DocumentUniqueId, doc.DocumentUniqueId);
            Assert.Equal(expected.DocumentResponses[0].Document, doc.Document);
        }, expectSourceGenFastPath: true);
    }

    [Fact]
    public async Task Iti80_provide_and_register_and_home_community_block_match_native_BCL()
    {
        var req = TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 30_000);
        var resp = TefcaSyntheticFixtures.CreateSuccessRegistryResponse();
        var header = TefcaSyntheticFixtures.CreateHomeCommunityBlock();

        await VerifyFullParityAsync(req, (expected, actual) =>
        {
            Assert.Single(actual.SubmitObjectsRequest!.RegistryObjectList!.ExtrinsicObjects!);
            Assert.Single(actual.SubmitObjectsRequest.RegistryObjectList.RegistryPackages!);
            Assert.Single(actual.SubmitObjectsRequest.RegistryObjectList.Associations!);
            var doc = Assert.Single(actual.Documents!);
            Assert.Equal("Document001", doc.Id);
            Assert.Equal(expected.Documents![0].Content, doc.Content);
        }, expectSourceGenFastPath: true);

        await VerifyFullParityAsync(resp, (expected, actual) =>
        {
            Assert.Equal(expected.Status, actual.Status);
        }, expectSourceGenFastPath: true);

        await VerifyFullParityAsync(header, (expected, actual) =>
        {
            Assert.Equal(expected.HomeCommunityId, actual.HomeCommunityId);
        }, expectSourceGenFastPath: true);
    }

    [Theory]
    [InlineData("native")]
    [InlineData("stx-reflection")]
    [InlineData("stx-sourcegen")]
    public async Task AspNetCore_raw_xml_endpoints_round_trip_all_four_TEFCA_transactions(string mode)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(k =>
        {
            k.AllowSynchronousIO = false;
            k.Limits.MaxRequestBodySize = 16 * 1024 * 1024;
            k.Listen(IPAddress.Loopback, 0);
        });

        IMvcCoreBuilder mvc = builder.Services.AddMvcCore()
            .AddApplicationPart(typeof(TefcaRawXmlController).Assembly);
        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(TefcaXmlContext.Default);
                break;
        }

        await using WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        // ITI-55
        var iti55Req = TefcaSyntheticFixtures.CreateIti55Request();
        byte[] iti55RespBytes = await PostXmlAsync(client, "tefca/iti55", StxSerializer.SerializeToUtf8Bytes(iti55Req, TefcaXmlContext.Default));
        var iti55Resp = StxSerializer.Deserialize<Iti55PatientDiscoveryResponse>(iti55RespBytes.AsSpan(), TefcaXmlContext.Default);
        Assert.Equal(iti55Req.Id!.Extension, iti55Resp!.Acknowledgement!.TargetMessage!.Id!.Extension);

        // ITI-38
        var iti38Req = TefcaSyntheticFixtures.CreateIti38Request();
        byte[] iti38RespBytes = await PostXmlAsync(client, "tefca/iti38", StxSerializer.SerializeToUtf8Bytes(iti38Req, TefcaXmlContext.Default));
        var iti38Resp = StxSerializer.Deserialize<Iti38AdhocQueryResponse>(iti38RespBytes.AsSpan(), TefcaXmlContext.Default);
        Assert.Equal(5, iti38Resp!.RegistryObjectList!.ExtrinsicObjects!.Count);

        // ITI-39
        var iti39Req = TefcaSyntheticFixtures.CreateIti39Request();
        byte[] iti39RespBytes = await PostXmlAsync(client, "tefca/iti39", StxSerializer.SerializeToUtf8Bytes(iti39Req, TefcaXmlContext.Default));
        var iti39Resp = StxSerializer.Deserialize<Iti39RetrieveDocumentSetResponse>(iti39RespBytes.AsSpan(), TefcaXmlContext.Default);
        Assert.True(iti39Resp!.DocumentResponses![0].Document!.Length >= 29_000);

        // ITI-80
        var iti80Req = TefcaSyntheticFixtures.CreateBenchmarkIti80Request(payloadSizeBytes: 30_000);
        byte[] iti80RespBytes = await PostXmlAsync(client, "tefca/iti80", StxSerializer.SerializeToUtf8Bytes(iti80Req, TefcaXmlContext.Default));
        var iti80Resp = StxSerializer.Deserialize<EbXmlRegistryResponse>(iti80RespBytes.AsSpan(), TefcaXmlContext.Default);
        Assert.Equal("urn:oasis:names:tc:ebxml-regrep:ResponseStatusType:Success", iti80Resp!.Status);
    }

    private static async Task<byte[]> PostXmlAsync(HttpClient client, string path, byte[] payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return await resp.Content.ReadAsByteArrayAsync();
    }

    private static async Task VerifyFullParityAsync<T>(T sample, Action<T, T> assertEqual, bool expectSourceGenFastPath) where T : class
    {
        // 1. Native BCL oracle
        var bcl = new BclSerializer(typeof(T));
        using var bclSw = new StringWriter();
        bcl.Serialize(bclSw, sample);
        var bclDoc = XDocument.Parse(bclSw.ToString());
        StripSchemaNamespaceDecls(bclDoc.Root!);

        // 2. Reflection string + UTF-8 bytes
        string reflXml = StxSerializer.Serialize(sample, s_stxOptions);
        byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(sample, s_stxOptions);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(reflBytes));
        Assert.True(XNode.DeepEquals(bclDoc.Root, XDocument.Parse(reflXml).Root), $"Reflection XML mismatch for {typeof(T).Name}");

        // 3. SourceGen string + UTF-8 bytes
        string sgXml = StxSerializer.Serialize(sample, TefcaXmlContext.Default);
        byte[] sgBytes = StxSerializer.SerializeToUtf8Bytes(sample, TefcaXmlContext.Default);
        Assert.Equal(reflXml, sgXml);
        Assert.Equal(reflBytes, sgBytes);

        if (expectSourceGenFastPath)
        {
            Assert.True(TefcaXmlContext.Default.TrySerialize(typeof(T), sample, out byte[]? fastBytes),
                $"Expected {typeof(T).Name} to hit SourceGen fast write.");
            Assert.Equal(sgBytes, fastBytes);
            Assert.True(TefcaXmlContext.Default.TryDeserialize(typeof(T), sgBytes, out object? fastObj),
                $"Expected {typeof(T).Name} to hit SourceGen fast read.");
            assertEqual(sample, Assert.IsType<T>(fastObj));
        }

        // 4. PipeWriter async serialize + PipeReader async deserialize + Stream async deserialize
        var writePipe = new Pipe();
        Task writeTask = Task.Run(async () =>
        {
            Exception? err = null;
            try
            {
                await StxSerializer.SerializeAsync(writePipe.Writer, sample, s_stxOptions);
            }
            catch (Exception ex)
            {
                err = ex;
                throw;
            }
            finally
            {
                await writePipe.Writer.CompleteAsync(err);
            }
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
            catch (Exception ex)
            {
                err = ex;
                throw;
            }
            finally
            {
                await readPipe.Writer.CompleteAsync(err);
            }
        });
        var fromPipe = await StxSerializer.DeserializeAsync<T>(readPipe.Reader, s_stxOptions);
        await readPipe.Reader.CompleteAsync();
        await feedTask;
        assertEqual(sample, fromPipe!);

        using var ms = new MemoryStream(reflBytes);
        var fromStream = await StxSerializer.DeserializeAsync<T>(ms, s_stxOptions);
        assertEqual(sample, fromStream!);

        // 5. Deserialize across string, span, SourceGen, and native BCL output
        assertEqual(sample, StxSerializer.Deserialize<T>(reflXml, s_stxOptions)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(reflBytes.AsSpan(), s_stxOptions)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(sgBytes.AsSpan(), TefcaXmlContext.Default)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(bclSw.ToString(), s_stxOptions)!);

        // 6. Native BCL can deserialize STX output
        using var stxSr = new StringReader(sgXml);
        assertEqual(sample, (T)bcl.Deserialize(stxSr)!);
    }

    private static void StripSchemaNamespaceDecls(XElement root)
    {
        foreach (var attr in root.Attributes().Where(a => a.IsNamespaceDeclaration &&
            (string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
             string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema", StringComparison.Ordinal))).ToArray())
            attr.Remove();
    }
}
