using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CoreXml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.WebUtilities;

namespace CoreXml.DocumentBenchmarks;

// Parses captures using a MIME reader independent of the WCF encoder.
// Only synthetic, successful exchanges are saved. No HTTP authorization,
// cookies, machine headers or production URLs are part of this witness.
internal static class WireOracle
{
    private static readonly XNamespace Env = Xds.Soap;
    private static readonly XNamespace Wsa = Xds.Addressing;
    private static readonly XNamespace App = TefcaNamespaces.XdsB;
    private static readonly XNamespace Rim = TefcaNamespaces.EbXmlRim;
    private static readonly XNamespace Rs = TefcaNamespaces.EbXmlRs;
    private static readonly XNamespace Lcm = TefcaNamespaces.EbXmlLcm;
    private static readonly XNamespace Xop = Xds.Xop;
    private static readonly JsonSerializerOptions s_indentedJson = new() { WriteIndented = true };
    private sealed record Part(string Id, string Type, string Transfer, byte[] Bytes);

    internal static async Task VerifyAsync(string path, DocumentRequest request, bool reply, Documents docs,
        bool mtom, string contentType, string transfer, long? contentLength, byte[] bytes)
    {
        Xds.Check(contentLength == null || contentLength == bytes.Length, "Wrong Content-Length.");
        MediaTypeHeaderValue media = MediaTypeHeaderValue.Parse(contentType);
        var parts = new Dictionary<string, Part>(StringComparer.Ordinal);
        Part root;
        if (mtom)
        {
            Xds.Check(Is(media, "multipart/related") && Is(MediaTypeHeaderValue.Parse(Parameter(media, "type")!), Xds.Mime) &&
                Is(MediaTypeHeaderValue.Parse(Parameter(media, "start-info")!), Xds.Media), "Wrong MTOM package media type.");
            using var input = new MemoryStream(bytes, writable: false);
            var mime = new MultipartReader(Parameter(media, "boundary")!, input) { BodyLengthLimit = 8L << 20 };
            string? first = null;
            while (await mime.ReadNextSectionAsync() is { } part)
            {
                var headers = part.Headers ?? throw new InvalidDataException("Part without headers.");
                string id = ContentId(headers["Content-ID"].Single()!);
                string encoding = headers["Content-Transfer-Encoding"].Single()!;
                using var content = new MemoryStream();
                await part.Body.CopyToAsync(content);
                Xds.Check(parts.TryAdd(id, new(id, part.ContentType!, encoding, content.ToArray())), "Duplicate Content-ID.");
                first ??= id;
            }
            string start = Parameter(media, "start") is { } selected ? ContentId(selected) : first!;
            root = parts[start];
            MediaTypeHeaderValue kind = MediaTypeHeaderValue.Parse(root.Type);
            Xds.Check(Is(kind, Xds.Mime) && Is(MediaTypeHeaderValue.Parse(Parameter(kind, "type")!), Xds.Media) &&
                (root.Transfer is "8bit" or "binary"), "Invalid XOP root.");
        }
        else
        {
            Xds.Check(Is(media, Xds.Media), "Text control was not SOAP 1.2.");
            root = new("root", contentType, "text", bytes);
        }

        using var xml = XmlReader.Create(new MemoryStream(root.Bytes, writable: false),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 8L << 20, CloseInput = true });
        XElement soap = XElement.Load(xml, LoadOptions.PreserveWhitespace);
        XElement head = soap.Elements(Env + "Header").Single();
        XElement body = soap.Elements(Env + "Body").Single().Elements().Single();
        string action = (request.Submit ? Xds.Put : Xds.Get) + (reply ? "Response" : "");
        Xds.Check(soap.Name == Env + "Envelope" && string.Equals(head.Elements(Wsa + "Action").Single().Value, action, StringComparison.Ordinal), "Wrong SOAP action.");
        if (reply)
        {
            Xds.Check(string.Equals(head.Elements(Wsa + "RelatesTo").Single().Value, request.Id, StringComparison.Ordinal), "Reply belongs to another request.");
            XElement status = request.Submit ? body : body.Elements(Rs + "RegistryResponse").Single();
            Xds.Check(status.Name == Rs + "RegistryResponse" && string.Equals((string?)status.Attribute("status"), Xds.Success, StringComparison.Ordinal), "Registry failure.");
        }
        else
        {
            Xds.Check(string.Equals(head.Element(Wsa + "To")?.Value, request.Endpoint.AbsoluteUri, StringComparison.Ordinal) &&
                string.Equals(head.Element(Wsa + "MessageID")?.Value, request.Id, StringComparison.Ordinal), "Wrong request addressing.");
        }

        var payloads = new List<XElement>();
        if (request.Submit && !reply)
        {
            Xds.Check(body.Name == App + "ProvideAndRegisterDocumentSetRequest", "Wrong ITI-41 root.");
            XElement list = body.Elements(Lcm + "SubmitObjectsRequest").Single().Elements(Rim + "RegistryObjectList").Single();
            var entries = list.Elements(Rim + "ExtrinsicObject").ToDictionary(e => (string)e.Attribute("id")!, StringComparer.Ordinal);
            payloads.AddRange(body.Elements(App + "Document"));
            Xds.Check(entries.Count == docs.Count && payloads.Count == docs.Count, "One metadata entry per document is required.");
            for (int i = 0; i < docs.Count; i++)
            {
                string id = (string)payloads[i].Attribute("id")!;
                Xds.Check(string.Equals(id, Documents.DocumentId(i), StringComparison.Ordinal) &&
                    string.Equals((string?)entries[id].Attribute("mimeType"), "application/octet-stream", StringComparison.Ordinal) &&
                    string.Equals((string?)entries[id].Elements(Rim + "ExternalIdentifier").Single().Attribute("value"), Documents.UniqueId(i), StringComparison.Ordinal),
                    "Submission references the wrong metadata entry.");
            }
        }
        else if (!request.Submit)
        {
            Xds.Check(body.Name == App + (reply ? "RetrieveDocumentSetResponse" : "RetrieveDocumentSetRequest"), "Wrong retrieval root.");
            XElement[] records = body.Elements(App + (reply ? "DocumentResponse" : "DocumentRequest")).ToArray();
            Xds.Check(records.Length == docs.Count, "Wrong retrieval count.");
            for (int i = 0; i < docs.Count; i++)
            {
                Xds.Check(string.Equals(records[i].Element(App + "RepositoryUniqueId")?.Value, Documents.Repository, StringComparison.Ordinal) &&
                    string.Equals(records[i].Element(App + "DocumentUniqueId")?.Value, Documents.UniqueId(i), StringComparison.Ordinal), "Lost retrieval identity.");
                if (!reply) continue;
                Xds.Check(string.Equals(records[i].Element(App + "mimeType")?.Value, "application/octet-stream", StringComparison.Ordinal), "Wrong content type.");
                payloads.Add(records[i].Elements(App + "Document").Single());
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        var results = new List<object>();
        for (int i = 0; i < payloads.Count; i++)
        {
            XElement element = payloads[i];
            byte[] actual;
            string? cid = null;
            if (mtom && docs.Size >= 768)
            {
                XElement include = element.Nodes().Single() as XElement ??
                    throw new InvalidDataException("The include must be the only child.");
                string href = (string)include.Attribute("href")!;
                Xds.Check(include.Name == Xop + "Include" && href.StartsWith("cid:", StringComparison.Ordinal) &&
                    !include.Nodes().Any(), "Expected exactly one XOP reference.");
                cid = Uri.UnescapeDataString(href[4..]);
                Xds.Check(seen.Add(cid) && parts.ContainsKey(cid), "Unknown or reused Content-ID.");
                Part part = parts[cid];
                Xds.Check(string.Equals(part.Transfer, "binary", StringComparison.Ordinal) && Is(MediaTypeHeaderValue.Parse(part.Type), "application/octet-stream"),
                    "Expected binary part.");
                actual = part.Bytes;
            }
            else
            {
                Xds.Check(!element.HasElements, "Small or text control must be inline.");
                actual = Convert.FromBase64String(element.Value);
            }
            string hash = Hash(actual);
            Xds.Check(actual.Length == docs.Size && actual.AsSpan().SequenceEqual(docs.Content[i]) && string.Equals(hash, docs.ExpectedHashes[i], StringComparison.Ordinal), "Wrong document bytes.");
            results.Add(new { id = Documents.DocumentId(i), cid, actual.Length, sha256 = hash });
        }
        int expectedAttachments = mtom && docs.Size >= 768 ? payloads.Count : 0;
        Xds.Check(soap.Descendants(Xop + "Include").Count() == expectedAttachments && (!mtom || seen.Count == parts.Count),
            "Unexpected MIME parts or includes.");
        Xds.Check(soap.Descendants(App + "Document").Count() == payloads.Count, "Unexpected document.");
        if (mtom)
        {
            using var file = new FileStream(path + ".xml", FileMode.CreateNew, FileAccess.Write);
            file.Write(root.Bytes);
        }
        using var summary = new FileStream(path + ".json", FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(summary, new
        {
            action, request.Id, contentType, transfer, contentLength, entityBytes = bytes.Length, sha256 = Hash(bytes),
            root = root.Id, rootSha256 = Hash(root.Bytes),
            parts = parts.Values.Select(p => new { p.Id, p.Type, p.Transfer, p.Bytes.Length, sha256 = Hash(p.Bytes) }),
            documents = results,
        }, s_indentedJson);
    }

    private static string Hash(byte[] input) => Convert.ToHexStringLower(SHA256.HashData(input));
    private static bool Is(MediaTypeHeaderValue value, string media) =>
        string.Equals(value.MediaType, media, StringComparison.OrdinalIgnoreCase);
    private static string? Parameter(MediaTypeHeaderValue value, string key) => value.Parameters
        .SingleOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value?.Trim('"');
    private static string ContentId(string text) => text is ['<', _, .., '>'] ? text[1..^1] :
        throw new InvalidDataException("Expected a bracketed MIME Content-ID.");
}
