using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.Healthcare.Contracts.Carequality;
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
[Route("carequality")]
public sealed class CarequalityRawXmlController : ControllerBase
{
    private static readonly BclSerializer s_bclCcda = new(typeof(CcdaClinicalDocument));
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [HttpPost("ccda")]
    public ActionResult<CcdaClinicalDocument> EchoCcda([FromBody] CcdaClinicalDocument doc)
    {
        if (doc.Component?.StructuredBody?.Components is not { Count: 5 })
            return BadRequest("Expected 5 C-CDA clinical sections.");
        return Ok(doc);
    }

    [HttpPost("unwrap-iti39/{mode}")]
    public ActionResult<CcdaClinicalDocument> UnwrapIti39ToCcda(string mode, [FromBody] Iti39RetrieveDocumentSetResponse resp)
    {
        if (resp.DocumentResponses is not { Count: > 0 } docs || docs[0].Document is not { Length: > 0 } rawDoc)
            return BadRequest("Missing embedded C-CDA document.");

        CcdaClinicalDocument? ccda = mode switch
        {
            "native" => DeserializeBclCcda(rawDoc),
            "stx-reflection" => StxSerializer.Deserialize<CcdaClinicalDocument>(rawDoc.AsSpan(), s_stxOptions),
            "stx-sourcegen" => StxSerializer.Deserialize<CcdaClinicalDocument>(rawDoc.AsSpan(), CarequalityXmlContext.Default),
            _ => null
        };
        if (ccda?.Component?.StructuredBody?.Components is not { Count: 5 })
            return BadRequest("Failed to parse inner C-CDA ClinicalDocument.");
        return Ok(ccda);
    }

    private static CcdaClinicalDocument? DeserializeBclCcda(byte[] rawDoc)
    {
        using var ms = new MemoryStream(rawDoc, writable: false);
        return (CcdaClinicalDocument?)s_bclCcda.Deserialize(ms);
    }
}

public sealed class CarequalityHealthcareTests
{
    private static readonly XmlSerializerOptions s_stxOptions = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
    };

    [Fact]
    public async Task Xua_WsseSecurity_Saml2_Assertion_round_trips_and_matches_native_BCL()
    {
        var header = CarequalitySyntheticFixtures.CreateXuaSecurityHeader();
        await VerifyFullParityAsync(header, (expected, actual) =>
        {
            Assert.Equal(expected.Timestamp!.Id, actual.Timestamp!.Id);
            Assert.Equal(expected.Assertion!.Id, actual.Assertion!.Id);
            Assert.Equal(expected.Assertion.Issuer!.Value, actual.Assertion.Issuer!.Value);
            Assert.Equal(expected.Assertion.Signature!.SignatureValue, actual.Assertion.Signature!.SignatureValue);
            Assert.Equal(expected.Assertion.Subject!.NameId!.Value, actual.Assertion.Subject!.NameId!.Value);
            var attributes = Assert.Single(actual.Assertion.AttributeStatements!).Attributes!;
            Assert.Equal(7, attributes.Count);
            SamlAttributeValue Claim(string name) => Assert.Single(Assert.Single(attributes,
                a => string.Equals(a.Name, name, StringComparison.Ordinal)).AttributeValues!);
            Assert.Equal(CarequalitySyntheticFixtures.SyntheticNpi, Claim("urn:oasis:names:tc:xspa:2.0:subject:npi").StringValue);
            Assert.Equal("307969004", Claim("urn:oasis:names:tc:xacml:2.0:subject:role").Role!.Code);
            Assert.Equal("TREATMENT", Claim("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse").PurposeOfUse!.Code);
        }, expectSourceGenFastPath: false);
    }

    [Fact]
    public async Task Legacy_nested_value_preserves_fast_and_segmented_paths()
    {
        var legacy = LegacyWsseSecurityHeader.From(CarequalitySyntheticFixtures.CreateXuaSecurityHeader());
        await VerifyFullParityAsync(legacy, (expected, actual) =>
        {
            Assert.Equal(expected.Timestamp!.Id, actual.Timestamp!.Id);
            Assert.Equal(expected.Assertion!.Id, actual.Assertion!.Id);
            Assert.Equal(expected.Assertion.Issuer!.Value, actual.Assertion.Issuer!.Value);
            Assert.Equal(expected.Assertion.Signature!.SignatureValue, actual.Assertion.Signature!.SignatureValue);
            Assert.Equal(expected.Assertion.Subject!.NameId!.Value, actual.Assertion.Subject!.NameId!.Value);
            Assert.Equal(7, actual.Assertion.AttributeStatement!.Attributes!.Count);
            LegacySamlAttributeValue Claim(string name) => Assert.Single(Assert.Single(actual.Assertion.AttributeStatement.Attributes,
                a => string.Equals(a.Name, name, StringComparison.Ordinal)).AttributeValues!);
            Assert.Equal(CarequalitySyntheticFixtures.SyntheticNpi, Claim("urn:oasis:names:tc:xspa:2.0:subject:npi").StringValue);
            Assert.Equal("307969004", Claim("urn:oasis:names:tc:xacml:2.0:subject:role").Role!.Code);
            Assert.Equal("TREATMENT", Claim("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse").PurposeOfUse!.Code);
        }, expectSourceGenFastPath: true, LegacyXuaContext.Default);
    }

    [Theory]
    [InlineData(10, 28_000)]      // ~30 KB small CCD
    [InlineData(92, 240_000)]     // ~250 KB medium CCD
    [InlineData(580, 1_500_000)]  // ~1.5 MiB large clinical history CCD
    public async Task Ccda_R21_ClinicalDocument_round_trips_and_matches_native_BCL(int entriesPerSection, int minExpectedBytes)
    {
        var doc = CarequalitySyntheticFixtures.CreateCcdaDocument(entriesPerSection);
        byte[] bytes = StxSerializer.SerializeToUtf8Bytes(doc, CarequalityXmlContext.Default);
        Assert.True(bytes.Length >= minExpectedBytes, $"Expected >= {minExpectedBytes:N0} B C-CDA XML, got {bytes.Length:N0} B.");

        await VerifyFullParityAsync(doc, (expected, actual) =>
        {
            Assert.Equal(expected.Id!.Extension, actual.Id!.Extension);
            Assert.Equal(expected.RecordTarget!.PatientRole!.Patient!.Name!.Family, actual.RecordTarget!.PatientRole!.Patient!.Name!.Family);
            Assert.Equal(5, actual.Component!.StructuredBody!.Components!.Count);
            for (int i = 0; i < 5; i++)
                Assert.Equal(entriesPerSection, actual.Component.StructuredBody.Components[i].Section!.Entries!.Count);
        }, expectSourceGenFastPath: true);
    }

    [Theory]
    [InlineData("native")]
    [InlineData("stx-reflection")]
    [InlineData("stx-sourcegen")]
    public async Task AspNetCore_Carequality_raw_xml_and_Iti39_unwrap_to_Ccda_pipeline_succeeds(string mode)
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
            .AddApplicationPart(typeof(CarequalityRawXmlController).Assembly);
        switch (mode)
        {
            case "native":
                mvc.AddXmlSerializerFormatters();
                break;
            case "stx-reflection":
                mvc.AddSystemTextXmlFormatters(new SystemTextXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddSystemTextXmlFormatters(CarequalityXmlContext.Default);
                break;
        }

        await using WebApplication app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));

        // 1. Standalone C-CDA R2.1 round-trip
        var ccda = CarequalitySyntheticFixtures.CreateCcdaDocument(entriesPerSection: 6);
        byte[] ccdaResp = await PostXmlAsync(client, "carequality/ccda", StxSerializer.SerializeToUtf8Bytes(ccda, CarequalityXmlContext.Default));
        var parsedCcda = StxSerializer.Deserialize<CcdaClinicalDocument>(ccdaResp.AsSpan(), CarequalityXmlContext.Default);
        Assert.Equal(5, parsedCcda!.Component!.StructuredBody!.Components!.Count);
        Assert.Equal(6, parsedCcda.Component.StructuredBody.Components[3].Section!.Entries!.Count);

        // 2. End-to-end unwrap ITI-39 Base64 -> deserialize inner C-CDA ClinicalDocument -> return C-CDA XML
        var iti39 = CarequalitySyntheticFixtures.CreateQbdxIti39ResponseWithCcda(entriesPerSection: 6);
        byte[] unwrapped = await PostXmlAsync(client, $"carequality/unwrap-iti39/{mode}", StxSerializer.SerializeToUtf8Bytes(iti39, CarequalityXmlContext.Default));
        var parsedUnwrapped = StxSerializer.Deserialize<CcdaClinicalDocument>(unwrapped.AsSpan(), CarequalityXmlContext.Default);
        Assert.Equal(ccda.Id!.Extension, parsedUnwrapped!.Id!.Extension);
        Assert.Equal(6, parsedUnwrapped.Component!.StructuredBody!.Components![0].Section!.Entries!.Count);
    }

    private static async Task<byte[]> PostXmlAsync(HttpClient client, string path, byte[] payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // XML prefix spelling can differ. Resolve type names before removing
    // namespace declarations, retaining every attribute and expanded name.
    private static void NormalizeHeader(XElement root)
    {
        XName typeName = XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
        var timestamp = root.Element(XName.Get("Timestamp", CarequalityNamespaces.Wsu))!;
        Assert.Null(timestamp.Attribute("Id"));
        Assert.Equal("TS-SYNTH-0001", (string?)timestamp.Attribute(XName.Get("Id", CarequalityNamespaces.Wsu)));
        foreach (string name in new[] { "Role", "PurposeOfUse" })
        {
            var code = Assert.Single(root.Descendants(XName.Get(name, CarequalityNamespaces.Hl7V3)));
            var type = code.Attribute(typeName)!;
            string[] parts = type.Value.Split(':');
            Assert.Equal("CE", parts[^1]);
            XNamespace? ns = parts.Length == 1 ? code.GetDefaultNamespace() : code.GetNamespaceOfPrefix(Assert.Single(parts[..^1]));
            Assert.Equal(CarequalityNamespaces.Hl7V3, ns?.NamespaceName);
            type.Value = XName.Get("CE", ns!.NamespaceName).ToString();
        }
        root.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
    }

    private static async Task VerifyFullParityAsync<T>(T sample, Action<T, T> assertEqual, bool expectSourceGenFastPath,
        XmlSerializerContext? context = null) where T : class
    {
        context ??= CarequalityXmlContext.Default;
        var bcl = new BclSerializer(typeof(T));
        using var bclSw = new StringWriter();
        bcl.Serialize(bclSw, sample);
        var bclDoc = XDocument.Parse(bclSw.ToString());
        if (sample is not WsseSecurityHeader)
        {
            foreach (var attr in bclDoc.Root!.Attributes().Where(a => a.IsNamespaceDeclaration &&
                (string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema-instance", StringComparison.Ordinal) ||
                 string.Equals(a.Value, "http://www.w3.org/2001/XMLSchema", StringComparison.Ordinal))).ToArray())
                attr.Remove();
        }

        string reflXml = StxSerializer.Serialize(sample, s_stxOptions);
        byte[] reflBytes = StxSerializer.SerializeToUtf8Bytes(sample, s_stxOptions);
        Assert.Equal(reflXml, Encoding.UTF8.GetString(reflBytes));
        XElement reflected = XElement.Parse(reflXml);
        if (sample is WsseSecurityHeader)
        {
            NormalizeHeader(bclDoc.Root!);
            NormalizeHeader(reflected);
        }
        Assert.True(XNode.DeepEquals(bclDoc.Root, reflected), $"Reflection XML mismatch for {typeof(T).Name}");

        string sgXml = StxSerializer.Serialize(sample, context);
        byte[] sgBytes = StxSerializer.SerializeToUtf8Bytes(sample, context);
        Assert.Equal(reflXml, sgXml);
        Assert.Equal(reflBytes, sgBytes);

        if (expectSourceGenFastPath)
        {
            Assert.True(context.TrySerialize(typeof(T), sample, out byte[]? fastBytes),
                $"Expected {typeof(T).Name} to hit SourceGen fast write.");
            Assert.Equal(sgBytes, fastBytes);
            Assert.True(context.TryDeserialize(typeof(T), sgBytes, out object? fastObj),
                $"Expected {typeof(T).Name} to hit SourceGen fast read.");
            assertEqual(sample, Assert.IsType<T>(fastObj));
        }

        // PipeWriter async serialize + chunked PipeReader async deserialize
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
        using var ms = new MemoryStream(reflBytes);
        try
        {
            if (sample is WsseSecurityHeader)
            {
                // Custom converters are synchronous on read. Preserve the explicit
                // streaming rejection instead of implicitly staging the document.
                var failure = await Assert.ThrowsAsync<NotSupportedException>(async () =>
                    await StxSerializer.DeserializeAsync<T>(readPipe.Reader, s_stxOptions));
                Assert.Contains("converter", failure.Message, StringComparison.OrdinalIgnoreCase);
                await Assert.ThrowsAsync<NotSupportedException>(async () =>
                    await StxSerializer.DeserializeAsync<T>(ms, context));
            }
            else
            {
                assertEqual(sample, (await StxSerializer.DeserializeAsync<T>(readPipe.Reader, s_stxOptions))!);
                assertEqual(sample, (await StxSerializer.DeserializeAsync<T>(ms, s_stxOptions))!);
            }
        }
        finally
        {
            await readPipe.Reader.CompleteAsync();
            await feedTask;
        }

        assertEqual(sample, StxSerializer.Deserialize<T>(reflXml, s_stxOptions)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(reflBytes.AsSpan(), s_stxOptions)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(sgBytes.AsSpan(), context)!);
        assertEqual(sample, StxSerializer.Deserialize<T>(bclSw.ToString(), s_stxOptions)!);

        using var stxSr = new StringReader(sgXml);
        assertEqual(sample, (T)bcl.Deserialize(stxSr)!);
    }
}
