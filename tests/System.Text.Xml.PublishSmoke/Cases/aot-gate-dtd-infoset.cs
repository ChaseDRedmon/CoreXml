using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.DtdInfoset;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyDtdInfoset()
    {
        byte[] catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="-//STX//DTD DITA Topic//EN" uri="dita/topic.dtd"/>
            </catalog>
            """u8.ToArray();

        byte[] topicDtd = """
            <!ATTLIST topic
              class CDATA "- topic/topic "
              domains CDATA "(topic hi-d)">
            <!ATTLIST title
              class CDATA "- topic/title ">
            <!NOTATION cgm PUBLIC "-//USA-DOD//NOTATION Computer Graphics Metafile//EN">
            <!ENTITY fig1 SYSTEM "graphics/fig1.cgm" NDATA cgm>
            """u8.ToArray();

        var resources = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dita/topic.dtd"] = topicDtd,
        };

        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(catalogXml, resources);
        var options = new DtdInfosetOptions
        {
            ExternalDtdResolver = resolver,
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        const string sampleXml = """
            <!DOCTYPE topic PUBLIC "-//STX//DTD DITA Topic//EN" "http://example.invalid/topic.dtd">
            <topic id="t1"><title>&alpha; &le; &beta; &mdash; &copy;</title></topic>
            """;

        using DtdInfosetDocument infoset = DtdInfosetReader.Parse(sampleXml, options);
        XmlElementView root = infoset.Document.RootElement;
        Require(string.Equals(root.GetAttribute("class"), "- topic/topic ", StringComparison.Ordinal), "DtdInfoset missing defaulted @class on topic");
        Require(string.Equals(root.GetAttribute("domains"), "(topic hi-d)", StringComparison.Ordinal), "DtdInfoset missing defaulted @domains on topic");
        Require(infoset.DefaultedAttributes.Count == 3, $"DtdInfoset expected 3 defaulted attrs, got {infoset.DefaultedAttributes.Count}");
        Require(infoset.TryGetUnparsedEntity("fig1", out XmlDtdUnparsedEntity? entity) && string.Equals(entity.NotationName, "cgm", StringComparison.Ordinal),
            "DtdInfoset unparsed ENTITY lookup failed");
        Require(infoset.TryGetNotation("cgm", out XmlDtdNotation? notation) && string.Equals(notation.PublicId, "-//USA-DOD//NOTATION Computer Graphics Metafile//EN", StringComparison.Ordinal),
            "DtdInfoset NOTATION lookup failed");
        Require(root.TryGetElement("title", out XmlElementView title), "DtdInfoset missing title element");
        string titleText = title.GetInnerText();
        Require(string.Equals(titleText, "\u03B1 \u2264 \u03B2 \u2014 \u00A9", StringComparison.Ordinal),
            "DtdInfoset MathML/JATS entity expansion mismatch: " + titleText);

        // Also exercise direct CatalogExternalResourceResolver fast path under AOT.
        var directOptions = new DtdInfosetOptions
        {
#pragma warning disable STX8030 // Intentionally exercises direct CatalogExternalResourceResolver fast path
            ExternalDtdResolver = resolver.Resolver,
#pragma warning restore STX8030
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalResources = 1, MaxExternalEntityDepth = 1 },
        };
        using DtdInfosetDocument directInfoset = DtdInfosetReader.Parse(sampleXml, directOptions);
        Require(directInfoset.DefaultedAttributes.Count == 3, "DtdInfoset direct CatalogExternalResourceResolver defaulted attr mismatch");

        Console.WriteLine("  OK System.Text.Xml.DtdInfoset (Catalog + direct CatalogExternalResourceResolver + DITA defaults + NDATA/NOTATION + MathML/JATS)");
    }
}
