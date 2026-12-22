using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CoreXml.Healthcare.Contracts.Tefca;
using System.Xml;
using System.Xml.Linq;

namespace CoreXml.DocumentBenchmarks;

// An independent client controls the SOAP, XML and MIME layouts. None of
// these steps run inside an allocation or throughput measurement.
internal sealed record DocumentRequest(byte[] Bytes, string ContentType, Uri Endpoint, string Id, bool Submit)
{
    private const string Boundary = "xds-test-06efb53b-6aac-44ad-9758-c371a6e72d34";
    private const string RootId = "root@example.invalid";
    private static readonly XNamespace App = TefcaNamespaces.XdsB;
    private static readonly XNamespace Rim = TefcaNamespaces.EbXmlRim;
    private static readonly XNamespace Lcm = TefcaNamespaces.EbXmlLcm;

    internal static DocumentRequest Create(Uri endpoint, Documents docs, bool submit, bool mtom)
    {
        using var payload = new MemoryStream();
        string type = Xds.Media + "; charset=utf-8";
        if (mtom)
        {
            type = $"multipart/related; type=\"{Xds.Mime}\"; start=\"<{RootId}>\"; boundary=\"{Boundary}\"; start-info=\"{Xds.Media}\"";
            StartPart(payload, RootId, $"{Xds.Mime}; charset=utf-8; type=\"{Xds.Media}\"", "8bit");
        }
        string id = "urn:uuid:" + Guid.NewGuid().ToString("D");
        using (var xml = XmlWriter.Create(payload, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false }))
        {
            xml.WriteStartElement("s", "Envelope", Xds.Soap);
            xml.WriteAttributeString("xmlns", "a", null, Xds.Addressing);
            xml.WriteStartElement("s", "Header", Xds.Soap);
            Address(xml, "Action", submit ? Xds.Put : Xds.Get);
            Address(xml, "To", endpoint.AbsoluteUri);
            xml.WriteElementString("a", "MessageID", Xds.Addressing, id);
            xml.WriteStartElement("a", "ReplyTo", Xds.Addressing);
            xml.WriteElementString("a", "Address", Xds.Addressing, Xds.Addressing + "/anonymous");
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteStartElement("s", "Body", Xds.Soap);
            if (submit) WriteSubmission(xml, docs, mtom);
            else WriteRetrieval(xml, docs.Count);
            xml.WriteEndElement();
            xml.WriteEndElement();
        }
        if (mtom)
        {
            if (submit && docs.Size >= 768)
            {
                // Reverse physical order to detect readers that ignore cid association.
                for (int i = docs.Count - 1; i >= 0; --i)
                {
                    payload.Write("\r\n"u8);
                    StartPart(payload, Documents.DocumentId(i) + "@example.invalid", "application/octet-stream", "binary");
                    payload.Write(docs.Content[i]);
                }
            }
            payload.Write(Encoding.ASCII.GetBytes($"\r\n--{Boundary}--\r\n"));
        }
        return new(payload.ToArray(), type, endpoint, id, submit);
    }

    private static void StartPart(Stream stream, string id, string media, string transfer) =>
        stream.Write(Encoding.ASCII.GetBytes($"--{Boundary}\r\nContent-Type: {media}\r\nContent-Transfer-Encoding: {transfer}\r\nContent-ID: <{id}>\r\n\r\n"));

    private static void Address(XmlWriter writer, string name, string value)
    {
        writer.WriteStartElement("a", name, Xds.Addressing);
        writer.WriteAttributeString("s", "mustUnderstand", Xds.Soap, "1");
        writer.WriteString(value);
        writer.WriteEndElement();
    }

    private static void WriteRetrieval(XmlWriter writer, int count)
    {
        var request = new XElement(App + "RetrieveDocumentSetRequest");
        for (int i = 0; i < count; i++)
        {
            request.Add(new XElement(App + "DocumentRequest",
                new XElement(App + "HomeCommunityId", "urn:oid:2.16.840.1.113883.3.99999.1"),
                new XElement(App + "RepositoryUniqueId", Documents.Repository),
                new XElement(App + "DocumentUniqueId", Documents.UniqueId(i))));
        }
        request.WriteTo(writer);
    }

    private static void WriteSubmission(XmlWriter writer, Documents docs, bool mtom)
    {
        writer.WriteStartElement("ProvideAndRegisterDocumentSetRequest", TefcaNamespaces.XdsB);
        var list = new XElement(Rim + "RegistryObjectList");
        for (int i = 0; i < docs.Count; ++i)
        {
            string doc = Documents.DocumentId(i);
            list.Add(new XElement(Rim + "ExtrinsicObject",
                new XAttribute("id", doc), new XAttribute("mimeType", "application/octet-stream"),
                new XAttribute("objectType", "urn:uuid:7edca82f-054d-47f2-a032-9b2a5b5186c1"),
                new XElement(Rim + "ExternalIdentifier", new XAttribute("id", "uid" + doc),
                    new XAttribute("registryObject", doc),
                    new XAttribute("identificationScheme", "urn:uuid:2e82c1f6-a085-4c72-9da3-8640a32e42ab"),
                    new XAttribute("value", Documents.UniqueId(i)))));
        }
        list.Add(new XElement(Rim + "RegistryPackage", new XAttribute("id", "Submission"),
            new XElement(Rim + "Classification", new XAttribute("id", "class"),
                new XAttribute("classifiedObject", "Submission"),
                new XAttribute("classificationNode", "urn:uuid:a54d6aa5-d40d-43f9-88c5-b4633d873bdd"))));
        for (int i = 0; i < docs.Count; i++)
        {
            string doc = Documents.DocumentId(i);
            list.Add(new XElement(Rim + "Association", new XAttribute("id", "member" + doc),
                new XAttribute("associationType", "urn:oasis:names:tc:ebxml-regrep:AssociationType:HasMember"),
                new XAttribute("sourceObject", "Submission"), new XAttribute("targetObject", doc),
                new XElement(Rim + "Slot", new XAttribute("name", "SubmissionSetStatus"),
                    new XElement(Rim + "ValueList", new XElement(Rim + "Value", "Original")))));
        }
        new XElement(Lcm + "SubmitObjectsRequest", list).WriteTo(writer);
        for (int i = 0; i < docs.Count; i++)
        {
            writer.WriteStartElement("Document", TefcaNamespaces.XdsB);
            writer.WriteAttributeString("id", Documents.DocumentId(i));
            if (mtom && docs.Size >= 768)
            {
                writer.WriteStartElement("xop", "Include", Xds.Xop);
                writer.WriteAttributeString("href", $"cid:{Documents.DocumentId(i)}%40example.invalid");
                writer.WriteEndElement();
            }
            else writer.WriteBase64(docs.Content[i], 0, docs.Content[i].Length);
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    internal HttpRequestMessage Message(bool chunked)
    {
        HttpContent content = chunked ? new Segments(Bytes) : new ByteArrayContent(Bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(ContentType);
        var request = new HttpRequestMessage(HttpMethod.Post, Endpoint) { Content = content, Version = HttpVersion.Version11 };
        if (chunked) request.Headers.TransferEncodingChunked = true;
        return request;
    }

    private sealed class Segments(byte[] wire) : HttpContent
    {
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            for (int offset = 0; offset < wire.Length; offset += 997)
            {
                await stream.WriteAsync(wire.AsMemory(offset, Math.Min(997, wire.Length - offset)), token);
                await stream.FlushAsync(token);
            }
        }
    }
}
