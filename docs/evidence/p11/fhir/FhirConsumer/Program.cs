using Microsoft.AspNetCore.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Xml.Json.AspNetCore;
using System.Xml.Linq;

var bridge = new FhirDirectoryBridge();
const string xml = "application/fhir+xml";
const string json = "application/fhir+json";
byte[] original = """<Organization xmlns="http://hl7.org/fhir"><id value="o1"/><active value="true"/><name value="Hôpital &amp; Clinic"/></Organization>"""u8.ToArray();
byte[] body = await ConvertAsync(original, xml, json);
using JsonDocument doc = JsonDocument.Parse(body);
if (doc.RootElement.GetProperty("resourceType").GetString() != "Organization" ||
    doc.RootElement.GetProperty("name").GetString() != "Hôpital & Clinic" ||
    doc.RootElement.GetProperty("id").GetString() != "o1" ||
    !doc.RootElement.GetProperty("active").GetBoolean())
    throw new InvalidDataException("Incorrect type or encoding");
var copy = await ConvertAsync(body, json, xml);
if (!XNode.DeepEquals(XElement.Parse(Encoding.UTF8.GetString(original)), XElement.Parse(Encoding.UTF8.GetString(copy))))
    throw new InvalidDataException("XML roundtrip");
Console.WriteLine($"PASS {Environment.Version} dynamic={RuntimeFeature.IsDynamicCodeSupported} bytes={original.Length}/{body.Length}/{copy.Length}");

async Task<byte[]> ConvertAsync(byte[] input, string type, string accept)
{
    var c = new DefaultHttpContext();
    using var request = new MemoryStream(input, writable: false);
    using var result = new MemoryStream();
    c.Request.Body = request;
    c.Request.ContentType = type;
    c.Request.ContentLength = input.Length;
    c.Request.Headers.Accept = accept;
    c.Response.Body = result;
    await bridge.TranscodeAsync(c);
    await c.Response.BodyWriter.CompleteAsync();
    await c.Request.BodyReader.CompleteAsync();
    if (c.Response.StatusCode != 200 || c.Response.ContentType != accept + "; charset=utf-8; fhirVersion=4.0")
        throw new InvalidDataException("Negotiation failed");
    return result.ToArray();
}
