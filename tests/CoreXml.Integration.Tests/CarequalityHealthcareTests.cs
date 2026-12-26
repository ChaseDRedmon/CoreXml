using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml;
using CoreXml.AspNetCore;
using CoreXml.Healthcare.Contracts.Carequality;
using CoreXml.Healthcare.Contracts.Tefca;
using CoreXml.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using BclSerializer = System.Xml.Serialization.XmlSerializer;
using StxSerializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Integration.Tests;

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

    [Test]
    public async Task Xua_WsseSecurity_Saml2_Assertion_round_trips_and_matches_native_BCL()
    {
        var header = CarequalitySyntheticFixtures.CreateXuaSecurityHeader();
        await VerifyFullParityAsync(header, (expected, actual) =>
        {
            actual.Timestamp!.Id.ShouldBe(expected.Timestamp!.Id);
            actual.Assertion!.Id.ShouldBe(expected.Assertion!.Id);
            actual.Assertion.Issuer!.Value.ShouldBe(expected.Assertion.Issuer!.Value);
            actual.Assertion.Signature!.SignatureValue.ShouldBe(expected.Assertion.Signature!.SignatureValue);
            actual.Assertion.Subject!.NameId!.Value.ShouldBe(expected.Assertion.Subject!.NameId!.Value);
            var attributes = (actual.Assertion.AttributeStatements!).ShouldHaveSingleItem().Attributes!;
            attributes.Count.ShouldBe(7);
            SamlAttributeValue Claim(string name) => (attributes.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ShouldHaveSingleItem().AttributeValues!).ShouldHaveSingleItem();
            Claim("urn:oasis:names:tc:xspa:2.0:subject:npi").StringValue.ShouldBe(CarequalitySyntheticFixtures.SyntheticNpi);
            Claim("urn:oasis:names:tc:xacml:2.0:subject:role").Role!.Code.ShouldBe("307969004");
            Claim("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse").PurposeOfUse!.Code.ShouldBe("TREATMENT");
        }, expectSourceGenFastPath: false);
    }

    [Test]
    public async Task Legacy_nested_value_preserves_fast_and_segmented_paths()
    {
        var legacy = LegacyWsseSecurityHeader.From(CarequalitySyntheticFixtures.CreateXuaSecurityHeader());
        await VerifyFullParityAsync(legacy, (expected, actual) =>
        {
            actual.Timestamp!.Id.ShouldBe(expected.Timestamp!.Id);
            actual.Assertion!.Id.ShouldBe(expected.Assertion!.Id);
            actual.Assertion.Issuer!.Value.ShouldBe(expected.Assertion.Issuer!.Value);
            actual.Assertion.Signature!.SignatureValue.ShouldBe(expected.Assertion.Signature!.SignatureValue);
            actual.Assertion.Subject!.NameId!.Value.ShouldBe(expected.Assertion.Subject!.NameId!.Value);
            actual.Assertion.AttributeStatement!.Attributes!.Count.ShouldBe(7);
            LegacySamlAttributeValue Claim(string name) => (actual.Assertion.AttributeStatement.Attributes.Where(a => string.Equals(a.Name, name, StringComparison.Ordinal)).ShouldHaveSingleItem().AttributeValues!).ShouldHaveSingleItem();
            Claim("urn:oasis:names:tc:xspa:2.0:subject:npi").StringValue.ShouldBe(CarequalitySyntheticFixtures.SyntheticNpi);
            Claim("urn:oasis:names:tc:xacml:2.0:subject:role").Role!.Code.ShouldBe("307969004");
            Claim("urn:oasis:names:tc:xspa:1.0:subject:purposeofuse").PurposeOfUse!.Code.ShouldBe("TREATMENT");
        }, expectSourceGenFastPath: true, LegacyXuaContext.Default);
    }
    [TestCase(10,28_000)]      // ~30 KB small CCD
    [TestCase(92,240_000)]     // ~250 KB medium CCD
    [TestCase(580,1_500_000)]  // ~1.5 MiB large clinical history CCD
    public async Task Ccda_R21_ClinicalDocument_round_trips_and_matches_native_BCL(int entriesPerSection, int minExpectedBytes)
    {
        var doc = CarequalitySyntheticFixtures.CreateCcdaDocument(entriesPerSection);
        byte[] bytes = StxSerializer.SerializeToUtf8Bytes(doc, CarequalityXmlContext.Default);
        (bytes.Length >= minExpectedBytes).ShouldBeTrue($"Expected >= {minExpectedBytes:N0} B C-CDA XML, got {bytes.Length:N0} B.");

        await VerifyFullParityAsync(doc, (expected, actual) =>
        {
            actual.Id!.Extension.ShouldBe(expected.Id!.Extension);
            actual.RecordTarget!.PatientRole!.Patient!.Name!.Family.ShouldBe(expected.RecordTarget!.PatientRole!.Patient!.Name!.Family);
            actual.Component!.StructuredBody!.Components!.Count.ShouldBe(5);
            for (int i = 0; i < 5; i++)
                actual.Component.StructuredBody.Components[i].Section!.Entries!.Count.ShouldBe(entriesPerSection);
        }, expectSourceGenFastPath: true);
    }
    [TestCase("native")]
    [TestCase("stx-reflection")]
    [TestCase("stx-sourcegen")]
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
                mvc.AddCoreXmlFormatters(new CoreXmlOptions(new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull }));
                break;
            case "stx-sourcegen":
                mvc.AddCoreXmlFormatters(CarequalityXmlContext.Default);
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
        parsedCcda!.Component!.StructuredBody!.Components!.Count.ShouldBe(5);
        parsedCcda.Component.StructuredBody.Components[3].Section!.Entries!.Count.ShouldBe(6);

        // 2. End-to-end unwrap ITI-39 Base64 -> deserialize inner C-CDA ClinicalDocument -> return C-CDA XML
        var iti39 = CarequalitySyntheticFixtures.CreateQbdxIti39ResponseWithCcda(entriesPerSection: 6);
        byte[] unwrapped = await PostXmlAsync(client, $"carequality/unwrap-iti39/{mode}", StxSerializer.SerializeToUtf8Bytes(iti39, CarequalityXmlContext.Default));
        var parsedUnwrapped = StxSerializer.Deserialize<CcdaClinicalDocument>(unwrapped.AsSpan(), CarequalityXmlContext.Default);
        parsedUnwrapped!.Id!.Extension.ShouldBe(ccda.Id!.Extension);
        parsedUnwrapped.Component!.StructuredBody!.Components![0].Section!.Entries!.Count.ShouldBe(6);
    }

    private static async Task<byte[]> PostXmlAsync(HttpClient client, string path, byte[] payload)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(payload) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        using HttpResponseMessage resp = await client.SendAsync(req);
        resp.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // XML prefix spelling can differ. Resolve type names before removing
    // namespace declarations, retaining every attribute and expanded name.
    private static void NormalizeHeader(XElement root)
    {
        XName typeName = XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance");
        var timestamp = root.Element(XName.Get("Timestamp", CarequalityNamespaces.Wsu))!;
        timestamp.Attribute("Id").ShouldBeNull();
        ((string?)timestamp.Attribute(XName.Get("Id", CarequalityNamespaces.Wsu))).ShouldBe("TS-SYNTH-0001");
        foreach (string name in new[] { "Role", "PurposeOfUse" })
        {
            var code = root.Descendants(XName.Get(name, CarequalityNamespaces.Hl7V3)).ShouldHaveSingleItem();
            var type = code.Attribute(typeName)!;
            string[] parts = type.Value.Split(':');
            parts[^1].ShouldBe("CE");
            XNamespace? ns = parts.Length == 1 ? code.GetDefaultNamespace() : code.GetNamespaceOfPrefix(parts[..^1].ShouldHaveSingleItem());
            (ns?.NamespaceName).ShouldBe(CarequalityNamespaces.Hl7V3);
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
        Encoding.UTF8.GetString(reflBytes).ShouldBe(reflXml);
        XElement reflected = XElement.Parse(reflXml);
        if (sample is WsseSecurityHeader)
        {
            NormalizeHeader(bclDoc.Root!);
            NormalizeHeader(reflected);
        }
        XNode.DeepEquals(bclDoc.Root, reflected).ShouldBeTrue($"Reflection XML mismatch for {typeof(T).Name}");

        string sgXml = StxSerializer.Serialize(sample, context);
        byte[] sgBytes = StxSerializer.SerializeToUtf8Bytes(sample, context);
        sgXml.ShouldBe(reflXml);
        sgBytes.ShouldBe(reflBytes);

        if (expectSourceGenFastPath)
        {
            context.TrySerialize(typeof(T), sample, out byte[]? fastBytes).ShouldBeTrue(                $"Expected {typeof(T).Name} to hit SourceGen fast write.");
            fastBytes.ShouldBe(sgBytes);
            context.TryDeserialize(typeof(T), sgBytes, out object? fastObj).ShouldBeTrue(                $"Expected {typeof(T).Name} to hit SourceGen fast read.");
            assertEqual(sample, fastObj.ShouldBeOfType<T>());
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
        pipeOut.ToArray().ShouldBe(reflBytes);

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
                var failure = await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
                    await StxSerializer.DeserializeAsync<T>(readPipe.Reader, s_stxOptions));
                failure.Message.ShouldContain("converter",Case.Insensitive);
                await ShouldlyTestExtensions.ShouldThrowExactAsync<NotSupportedException>(async () =>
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
