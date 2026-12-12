using System.Net;
using System.Net.Http.Headers;
using System.Text.Xml.Healthcare.Contracts.Tefca;
using System.Text.Xml.Serialization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.WebUtilities;
using static System.Text.Xml.Healthcare.Contracts.Tefca.TefcaNamespaces;
using static System.Text.Xml.Healthcare.Contracts.Tefca.XdsMetadataFixtures;
using StockSerializer = System.Xml.Serialization.XmlSerializer;

namespace System.Text.Xml.CoreWCF.Tests;

// One receiver per host. Generate requests independently of the receiving formatter.
internal sealed record XdsWire(string ContentType, byte[] Bytes)
{
    private const string SoapType = "application/soap+xml";
    private const string XopType = "application/xop+xml";
    private const string Root = "root@example.invalid";
    private const string Boundary = "stx-test-5ea2f5750e6a4f19882e2641";
    private static readonly XNamespace Env = "http://www.w3.org/2003/05/soap-envelope";
    private static readonly XNamespace Wsa = "http://www.w3.org/2005/08/addressing";
    private static readonly XNamespace Xop = "http://www.w3.org/2004/08/xop/include";
    private static readonly XmlSerializerOptions Reflection = new() { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull };

    internal static XElement Write<T>(T value, string mode)
    {
        switch (mode)
        {
            case "stock":
                // LINQ to XML's writer has no WriteBase64 implementation.
                using (var stream = new MemoryStream())
                {
                    new StockSerializer(typeof(T)).Serialize(stream, value);
                    stream.Position = 0;
                    return XElement.Load(stream);
                }
            case "reflection": return XElement.Parse(XmlSerializer.Serialize(value, Reflection));
            case "generated": return XElement.Parse(XmlSerializer.Serialize(value, TefcaXmlContext.Default));
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    internal static T Read<T>(XElement input, string mode)
    {
        switch (mode)
        {
            case "stock":
                // Use a reader that supports ReadElementContentAsBase64.
                using (var text = new StringReader(input.ToString(SaveOptions.DisableFormatting)))
                using (var reader = XmlReader.Create(text)) return (T)new StockSerializer(typeof(T)).Deserialize(reader);
            case "reflection": return XmlSerializer.Deserialize<T>(input.ToString(SaveOptions.DisableFormatting), Reflection);
            case "generated": return XmlSerializer.Deserialize<T>(input.ToString(SaveOptions.DisableFormatting), TefcaXmlContext.Default);
            default: throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    internal static Iti80ProvideAndRegisterDocumentSetRequest Submission(string scenario)
    {
        var message = Provide(TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(4096),
            TefcaSyntheticFixtures.CreateSyntheticClinicalXmlBytes(8192));
        var slots = message.SubmitObjectsRequest.RegistryObjectList.ExtrinsicObjects[1].Slots;
        if (scenario is "bad-hash" or "bad-size")
        {
            string name = scenario[4..];
            slots.Single(s => string.Equals(s.Name, name, StringComparison.Ordinal)).ValueList.Values[0] =
                scenario is "bad-hash" ? new string('0', 40) : "1";
        }
        return message;
    }

    internal static (string Path, string Action, string Reply, XElement Body) Case(string scenario, string mode) =>
        scenario switch
        {
            "query" or "all-dates" => ("/query", Iti38Action, Iti38ReplyAction, Write(FindDocuments(scenario is "query"), mode)),
            "retrieve" => ("/documents", Iti39Action, Iti39ReplyAction, Write(Retrieve(), mode)),
            "provide" or "queued" or "unavailable" or "bad-size" or "bad-hash" =>
                ("/documents", Iti80Action, Iti80ReplyAction, Write(Submission(scenario), mode)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };

    internal static XdsWire Encode(Uri endpoint, string action, string id, XElement input)
    {
        var body = new XElement(input);
        var header = new XElement(Env + "Header",
            new XElement(Wsa + "Action", new XAttribute(Env + "mustUnderstand", "1"), action),
            new XElement(Wsa + "To", new XAttribute(Env + "mustUnderstand", "1"), endpoint.AbsoluteUri),
            new XElement(Wsa + "MessageID", id),
            new XElement(Wsa + "ReplyTo", new XElement(Wsa + "Address", Wsa.NamespaceName + "/anonymous")));
        var attachments = new List<(string Id, byte[] Data)>();
        if (action is Iti80Action)
        {
            XNamespace xdr = Xdr;
            header.Add(new XElement(xdr + "homeCommunityBlock", new XAttribute(Env + "mustUnderstand", "1"),
                new XElement(xdr + "homeCommunityId", TefcaSyntheticFixtures.SyntheticResponderCommunityOid)));
            foreach (var element in body.Elements(XName.Get("Document", XdsB)))
            {
                string cid = element.Attribute("id").Value + "@example.invalid";
                attachments.Add((cid, Convert.FromBase64String(element.Value)));
                element.ReplaceNodes(new XElement(Xop + "Include", new XAttribute("href", "cid:" + cid)));
            }
            if (attachments.Count != 2) throw new InvalidDataException("Missing documents.");
        }
        var envelope = new XElement(Env + "Envelope", new XAttribute(XNamespace.Xmlns + "s", Env.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "a", Wsa.NamespaceName), header, new XElement(Env + "Body", body));
        byte[] soap = Encoding.UTF8.GetBytes(envelope.ToString(SaveOptions.DisableFormatting));
        if (action is Iti38Action)
            return new($"{SoapType}; charset=utf-8; action=\"{action}\"", soap);

        using var stream = new MemoryStream();
        WritePart(stream, Root, $"{XopType}; charset=utf-8; type=\"{SoapType}\"", "8bit", soap);
        // Match by CID and document ID even when physical MIME order differs.
        for (int i = attachments.Count - 1; i >= 0; i--)
            WritePart(stream, attachments[i].Id, "application/octet-stream", "binary", attachments[i].Data);
        stream.Write(Encoding.ASCII.GetBytes($"--{Boundary}--\r\n"));
        return new($"multipart/related; type=\"{XopType}\"; start=\"<{Root}>\"; boundary=\"{Boundary}\"; start-info=\"{SoapType}\"", stream.ToArray());
    }

    private static void WritePart(Stream stream, string id, string type, string transfer, byte[] bytes)
    {
        stream.Write(Encoding.ASCII.GetBytes($"--{Boundary}\r\nContent-Type: {type}\r\nContent-Transfer-Encoding: {transfer}\r\nContent-ID: <{id}>\r\n\r\n"));
        stream.Write(bytes);
        stream.Write("\r\n"u8);
    }

    internal async Task<XdsWire> SendAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        using var content = new ByteArrayContent(Bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(ContentType);
        using var response = await client.PostAsync(path, content, cancellationToken);
        byte[] data = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException($"Synthetic gateway returned {response.StatusCode}. {Encoding.UTF8.GetString(data, 0, Math.Min(1500, data.Length))}");
        return new(response.Content.Headers.ContentType.ToString(), data);
    }

    internal async Task<XElement> BodyAsync(string action, string relatesTo)
    {
        var media = MediaTypeHeaderValue.Parse(ContentType);
        byte[] xml = Bytes;
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (action is Iti38ReplyAction)
        {
            RequireMedia(media, SoapType);
        }
        else
        {
            RequireMedia(media, "multipart/related");
            RequireMedia(MediaTypeHeaderValue.Parse(Parameter(media, "type")), XopType);
            RequireMedia(MediaTypeHeaderValue.Parse(Parameter(media, "start-info")), SoapType);
            using var input = new MemoryStream(Bytes, writable: false);
            var mime = new MultipartReader(Parameter(media, "boundary"), input) { BodyLengthLimit = 4 << 20 };
            string root = Parameter(media, "start");
            while (await mime.ReadNextSectionAsync() is { } section)
            {
                string cid = section.Headers["Content-ID"].Single();
                string encoding = section.Headers["Content-Transfer-Encoding"].Single();
                var partType = MediaTypeHeaderValue.Parse(section.ContentType);
                if (string.Equals(cid, root, StringComparison.Ordinal))
                {
                    RequireMedia(partType, XopType);
                    RequireMedia(MediaTypeHeaderValue.Parse(Parameter(partType, "type")), SoapType);
                    if (encoding is not ("8bit" or "binary")) throw new InvalidDataException("Unexpected root encoding.");
                }
                else if (encoding is not "binary") throw new InvalidDataException("Unexpected part encoding.");
                using var data = new MemoryStream();
                await section.Body.CopyToAsync(data);
                parts.Add(cid, data.ToArray());
            }
            if (!parts.Remove(root, out xml)) throw new InvalidDataException("Missing root part.");
        }

        using var source = new MemoryStream(xml, writable: false);
        using var reader = XmlReader.Create(source, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            MaxCharactersInDocument = 4 << 20,
        });
        var envelope = XElement.Load(reader);
        var header = envelope.Elements(Env + "Header").Single();
        if (envelope.Name != Env + "Envelope" ||
            !string.Equals(header.Elements(Wsa + "Action").Single().Value, action, StringComparison.Ordinal) ||
            !string.Equals(header.Elements(Wsa + "RelatesTo").Single().Value, relatesTo, StringComparison.Ordinal))
            throw new InvalidDataException("Unexpected reply addressing.");
        var body = envelope.Elements(Env + "Body").Single().Elements().Single();
        var includes = body.Descendants(Xop + "Include").ToArray();
        if (includes.Length != (action is Iti39ReplyAction ? 1 : 0))
            throw new InvalidDataException("Missing or unexpected optimized reply.");
        foreach (var include in includes)
        {
            string href = include.Attribute("href").Value;
            if (include.Parent.Name != XName.Get("Document", XdsB) || !href.StartsWith("cid:", StringComparison.Ordinal) ||
                !parts.Remove("<" + Uri.UnescapeDataString(href[4..]) + ">", out byte[] content))
                throw new InvalidDataException("Unmatched include.");
            include.ReplaceWith(Convert.ToBase64String(content));
        }
        if (parts.Count != 0) throw new InvalidDataException("Unmatched reply attachment.");
        return body;
    }

    private static string Parameter(MediaTypeHeaderValue type, string name) =>
        type.Parameters.Single(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value.Trim('"');

    private static void RequireMedia(MediaTypeHeaderValue type, string expected)
    {
        if (!string.Equals(type.MediaType, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Unexpected media type {type}.");
    }
}
