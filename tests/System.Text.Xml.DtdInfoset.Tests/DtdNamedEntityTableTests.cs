using System.Text;
using System.Text.Xml;
using System.Text.Xml.DtdInfoset;
using Xunit;

namespace SystemTextXml.DtdInfoset.Tests;

public sealed class DtdNamedEntityTableTests
{
    [Fact]
    public void MathMlAndJats_IsLargeValidAndExcludesPredefinedEntities()
    {
        DtdNamedEntityTable table = DtdNamedEntityTable.MathMlAndJats;
        Assert.True(table.Count >= 150, $"Expected >= 150 MathML/JATS entities, got {table.Count}.");

        foreach (string predefined in new[] { "lt", "gt", "amp", "apos", "quot" })
        {
            Assert.False(table.TryGetValue(predefined, out _));
        }

        foreach (KeyValuePair<string, string> entry in table.Entities)
        {
            Assert.True(XmlName.IsValidNCName(entry.Key), $"Invalid NCName: {entry.Key}");
            Assert.True(XmlName.IsValidXmlChars(entry.Value, XmlVersion.Xml10), $"Invalid XML 1.0 chars for {entry.Key}");
        }
    }

    [Fact]
    public void Create_RejectsPredefinedInvalidNamesIllegalCharsDuplicatesAndLimits()
    {
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("amp", "&")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("lt", "<")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("1bad", "x")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("a:b", "x")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("bad", "\0")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("sur", "\uD800")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("big", new string('a', 65))]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("dup", "a"), new("dup", "b")]));
        Assert.Throws<ArgumentException>(() => DtdNamedEntityTable.Create([new("a", "1"), new("b", "2")], maxEntries: 1));
    }

    [Fact]
    public void MathMlAndJats_ResolvesWithoutIo_AndLeavesCommentsCDataPisUntouched()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <?style &alpha;?>
            <!-- &beta; -->
            <article note="1 &times; 2 &le; 3">
              <p>&alpha; + &beta; = &gamma;&mdash;&copy;&nbsp;&infin;&rarr;&forall;</p>
              <raw><![CDATA[&alpha; &mdash; untouched]]></raw>
              <!-- &delta; untouched -->
              <?pi &epsilon; untouched?>
            </article>
            """;

        var options = new DtdInfosetOptions
        {
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            ExternalDtdResolver = null,
        };

        using DtdInfosetDocument infoset = DtdInfosetReader.Parse(xml, options);
        Assert.Equal("1 \u00D7 2 \u2264 3", infoset.Document.RootElement.GetAttribute("note"));
        Assert.True(infoset.Document.RootElement.TryGetElement("p", out var p));
        Assert.Equal("\u03B1 + \u03B2 = \u03B3\u2014\u00A9\u00A0\u221E\u2192\u2200", p.GetInnerText());

        Assert.True(infoset.Document.RootElement.TryGetElement("raw", out var raw));
        Assert.Equal("&alpha; &mdash; untouched", raw.GetInnerText());

        string utf8 = Encoding.UTF8.GetString(infoset.Utf8Bytes.Span);
        Assert.Contains("<?style &alpha;?>", utf8, StringComparison.Ordinal);
        Assert.Contains("<!-- &beta; -->", utf8, StringComparison.Ordinal);
        Assert.Contains("<!-- &delta; untouched -->", utf8, StringComparison.Ordinal);
        Assert.Contains("<?pi &epsilon; untouched?>", utf8, StringComparison.Ordinal);
        Assert.DoesNotContain("<!DOCTYPE", utf8, StringComparison.Ordinal);
    }

    [Fact]
    public void NamedEntityTable_RejectsNonAllowlisted_RespectsStandaloneYes_AndDtdOverrides()
    {
        var options = new DtdInfosetOptions
        {
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        // Non-allowlisted entity is rejected.
        Assert.Throws<XmlProcessingException>(() => DtdInfosetReader.Parse("<doc>&nonexistent;</doc>", options));

        // XML 1.0 §2.9 standalone="yes" refuses undeclared external entities even with NamedEntityTable.
        Assert.Throws<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<?xml version=\"1.0\" standalone=\"yes\"?><doc>&alpha;</doc>", options));

        // Internal DTD declaration takes precedence over NamedEntityTable (first-declaration-wins).
        using (DtdInfosetDocument internalWin = DtdInfosetReader.Parse(
            "<!DOCTYPE doc [<!ENTITY alpha \"CUSTOM\">]><doc>&alpha;|&beta;</doc>",
            options))
        {
            Assert.Equal("CUSTOM|\u03B2", internalWin.Document.RootElement.GetInnerText());
        }

        // Catalog-jailed external DTD takes precedence over NamedEntityTable with MaxExternalResources = 1 and MaxExternalEntityDepth = 1.
        CatalogJailedDtdResolver jailed = CatalogJailedDtdResolver.FromInMemoryCatalog(
            "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"urn:ext\" uri=\"ext.dtd\"/></catalog>"u8,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                ["ext.dtd"] = "<!ENTITY alpha \"EXT\">"u8.ToArray(),
            });
        using (DtdInfosetDocument extWin = DtdInfosetReader.Parse(
            "<!DOCTYPE doc SYSTEM \"urn:ext\"><doc>&alpha;|&beta;</doc>",
            new DtdInfosetOptions
            {
                ExternalDtdResolver = jailed,
                ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalResources = 1, MaxExternalEntityDepth = 1 },
                NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            }))
        {
            Assert.Equal("EXT|\u03B2", extWin.Document.RootElement.GetInnerText());
        }

        // Opaque custom IXmlExternalResourceResolver (not CatalogJailedDtdResolver) also respects precedence via wrapper PE.
        var customResolver = new CustomOpaqueResolver("<!ENTITY alpha \"OPAQUE\">");
        using (DtdInfosetDocument opaqueWin = DtdInfosetReader.Parse(
            "<!DOCTYPE doc SYSTEM \"urn:opaque\"><doc>&alpha;|&beta;</doc>",
            new DtdInfosetOptions
            {
                ExternalDtdResolver = customResolver,
                NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            }))
        {
            Assert.Equal("OPAQUE|\u03B2", opaqueWin.Document.RootElement.GetInnerText());
            Assert.Equal(1, customResolver.ExternalSubsetRequests);
        }
    }

    [Fact]
    public void NamedEntityTable_SupportsEmptyDoctypeAndUtf16Streams()
    {
        var options = new DtdInfosetOptions
        {
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        using (DtdInfosetDocument emptyDt = DtdInfosetReader.Parse("<!DOCTYPE doc><doc>&Omega;</doc>", options))
        {
            Assert.Equal("\u03A9", emptyDt.Document.RootElement.GetInnerText());
        }

        byte[] utf16Bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><doc>&lambda;</doc>")];
        using (var ms = new MemoryStream(utf16Bytes))
        using (DtdInfosetDocument fromUtf16 = DtdInfosetReader.Parse(ms, options))
        {
            Assert.Equal("\u03BB", fromUtf16.Document.RootElement.GetInnerText());
        }
    }

    private sealed class CustomOpaqueResolver(string dtdText) : IXmlExternalResourceResolver
    {
        public int ExternalSubsetRequests { get; private set; }

        public XmlExternalResource? Resolve(XmlExternalResourceRequest request)
        {
            if (request.Kind == XmlExternalResourceKind.ExternalDtdSubset &&
                string.Equals(request.SystemId, "urn:opaque", StringComparison.Ordinal))
            {
                ExternalSubsetRequests++;
                return XmlExternalResource.FromString(dtdText, "urn:opaque-resolved");
            }

            return null;
        }
    }
}
