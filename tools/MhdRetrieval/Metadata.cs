using System.Net.Http.Headers;
using System.Net.Http.Xml;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml.Linq;
using static MhdRetrieval.Profile;

namespace MhdRetrieval;

internal sealed record Document(string Id, string Identifier, string Path, string MediaType, int Size, string Sha256);

internal static class Metadata
{
    private static readonly XNamespace Ns = Fhir;
    private static readonly XmlSerializerOptions Reflection = new()
    {
        DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow,
    };

    internal static byte[] Literal(string origin) =>
        Encoding.UTF8.GetBytes(File.ReadAllText("metadata.xml").Replace("https://mhd.example.invalid", origin,
            StringComparison.Ordinal));

    internal static async Task<byte[]> EmitAsync(string origin, Document[] docs, bool generated)
    {
        static Primitive P(string value) => new() { Value = value };

        var bundle = new SearchResult
        {
            Id = P(docs.Length == 0 ? "empty" : "two-documents"),
            Kind = P("searchset"),
            Total = P(docs.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Link = new() { Relation = P("self"), Url = P(origin + Query) },
        };
        foreach (Document doc in docs)
        {
            bundle.Entries.Add(new Entry
            {
                FullUrl = P(origin + "/fhir/DocumentReference/" + doc.Id),
                Resource = new()
                {
                    Document = new()
                    {
                        Id = P(doc.Id),
                        Meta = new() { Profile = P(Minimal) },
                        MasterIdentifier = new()
                        {
                            Type = new() { Coding = new() { System = P(Profile.Type), Code = P("uniqueId") } },
                            System = P("urn:ietf:rfc:3986"),
                            Value = P(doc.Identifier),
                        },
                        Status = P("current"),
                        Subject = new() { Reference = P(Patient) },
                        Content = [new() { Attachment = new()
                        {
                            MediaType = P(doc.MediaType),
                            Url = P(origin + doc.Path),
                        } }],
                    },
                },
                Search = new() { Mode = P("match") },
            });
        }
        var media = new MediaTypeHeaderValue(Media);
        using var content = generated ? XmlContent.Create(bundle, MhdContext.Default, media)
            : XmlContent.Create(bundle, media, Reflection);
        return await content.ReadAsByteArrayAsync();
    }

    internal static async Task<SearchResult> BindAsync(HttpContent body, bool generated, CancellationToken token) =>
        (generated ? await body.ReadFromXmlAsync<SearchResult>(MhdContext.Default, token)
            : await body.ReadFromXmlAsync<SearchResult>(Reflection, token))
        ?? throw new InvalidDataException("Null search bundle.");

    // Independent, namespace-sensitive checks on each response as it will go on the wire.
    internal static void Inspect(byte[] bytes, string origin, Document[] order)
    {
        static XElement One(XElement parent, string name) => parent.Elements(Ns + name).Single();
        static void Value(XElement parent, string name, string expected)
        {
            if (!string.Equals(One(parent, name).Attribute("value")?.Value, expected, StringComparison.Ordinal))
                throw new InvalidDataException($"Incorrect {name}.");
        }

        using var input = new MemoryStream(bytes, writable: false);
        XElement bundle = XElement.Load(input);
        var entries = bundle.Elements(Ns + "entry").ToArray();
        if (bundle.Name != Ns + "Bundle" || entries.Length != order.Length || bundle.Descendants(Ns + "data").Any() ||
            bundle.Descendants(Ns + "Binary").Any())
            throw new InvalidDataException("Wrong bundle or inline binary.");
        Value(bundle, "type", "searchset");
        Value(bundle, "total", order.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Value(One(bundle, "link"), "relation", "self");
        Value(One(bundle, "link"), "url", origin + Query);
        for (int i = 0; i < entries.Length; ++i)
        {
            Document doc = order[i];
            Value(entries[i], "fullUrl", origin + "/fhir/DocumentReference/" + doc.Id);
            Value(One(entries[i], "search"), "mode", "match");
            var reference = One(One(entries[i], "resource"), "DocumentReference");
            Value(reference, "id", doc.Id);
            Value(One(reference, "meta"), "profile", Minimal);
            Value(reference, "status", "current");
            Value(One(reference, "subject"), "reference", Patient);
            var identifier = One(reference, "masterIdentifier");
            Value(identifier, "value", doc.Identifier);
            Value(identifier, "system", "urn:ietf:rfc:3986");
            var coding = One(One(identifier, "type"), "coding");
            Value(coding, "system", Profile.Type);
            Value(coding, "code", "uniqueId");
            var attachment = One(One(reference, "content"), "attachment");
            Value(attachment, "contentType", doc.MediaType);
            Value(attachment, "url", origin + doc.Path);
        }
    }
}
