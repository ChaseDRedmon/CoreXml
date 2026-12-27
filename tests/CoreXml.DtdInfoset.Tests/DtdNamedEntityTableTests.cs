using System.Text;
using CoreXml;
using CoreXml.Catalogs;
using CoreXml.DtdInfoset;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.DtdInfoset.Tests;

public sealed class DtdNamedEntityTableTests
{
    [Test]
    public void MathMlAndJats_IsLargeValidAndExcludesPredefinedEntities()
    {
        DtdNamedEntityTable table = DtdNamedEntityTable.MathMlAndJats;
        (table.Count >= 150).ShouldBeTrue($"Expected >= 150 MathML/JATS entities, got {table.Count}.");

        foreach (string predefined in new[] { "lt", "gt", "amp", "apos", "quot" })
        {
            table.TryGetValue(predefined, out _).ShouldBeFalse();
        }

        table.TryGetValue("phi", out string? phi).ShouldBeTrue();
        table.TryGetValue("varphi", out string? varphi).ShouldBeTrue();
        phi.ShouldBe("\u03D5");
        varphi.ShouldBe("\u03C6");
        string.Equals(phi, varphi, StringComparison.Ordinal).ShouldBeFalse();

        foreach (KeyValuePair<string, string> entry in table.Entities)
        {
            XmlName.IsValidNCName(entry.Key).ShouldBeTrue($"Invalid NCName: {entry.Key}");
            XmlName.IsValidXmlChars(entry.Value, XmlVersion.Xml10).ShouldBeTrue($"Invalid XML 1.0 chars for {entry.Key}");
        }
    }

    [Test]
    public void Create_RejectsPredefinedInvalidNamesIllegalCharsDuplicatesAndLimits()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("amp", "&")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("lt", "<")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("1bad", "x")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("a:b", "x")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("bad", "\0")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("sur", "\uD800")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("big", new string('a', 65))]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("dup", "a"), new("dup", "b")]));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => DtdNamedEntityTable.Create([new("a", "1"), new("b", "2")], maxEntries: 1));
    }

    [Test]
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
        infoset.Document.RootElement.GetAttribute("note").ShouldBe("1 \u00D7 2 \u2264 3");
        infoset.Document.RootElement.TryGetElement("p", out var p).ShouldBeTrue();
        p.GetInnerText().ShouldBe("\u03B1 + \u03B2 = \u03B3\u2014\u00A9\u00A0\u221E\u2192\u2200");

        infoset.Document.RootElement.TryGetElement("raw", out var raw).ShouldBeTrue();
        raw.GetInnerText().ShouldBe("&alpha; &mdash; untouched");

        string utf8 = Encoding.UTF8.GetString(infoset.Utf8Bytes.Span);
        utf8.ShouldContain("<?style &alpha;?>",Shouldly.Case.Sensitive);
        utf8.ShouldContain("<!-- &beta; -->",Shouldly.Case.Sensitive);
        utf8.ShouldContain("<!-- &delta; untouched -->",Shouldly.Case.Sensitive);
        utf8.ShouldContain("<?pi &epsilon; untouched?>",Shouldly.Case.Sensitive);
        utf8.ShouldNotContain("<!DOCTYPE",Shouldly.Case.Sensitive);
    }

    [Test]
    public void NamedEntityTable_RejectsNonAllowlisted_RespectsStandaloneYes_AndDtdOverrides()
    {
        var options = new DtdInfosetOptions
        {
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        // Non-allowlisted entity is rejected.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => DtdInfosetReader.Parse("<doc>&nonexistent;</doc>", options));

        // XML 1.0 §2.9 standalone="yes" refuses undeclared external entities even with NamedEntityTable.
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            DtdInfosetReader.Parse("<?xml version=\"1.0\" standalone=\"yes\"?><doc>&alpha;</doc>", options));

        // Internal DTD declaration takes precedence over NamedEntityTable (first-declaration-wins).
        using (DtdInfosetDocument internalWin = DtdInfosetReader.Parse(
            "<!DOCTYPE doc [<!ENTITY alpha \"CUSTOM\">]><doc>&alpha;|&beta;</doc>",
            options))
        {
            internalWin.Document.RootElement.GetInnerText().ShouldBe("CUSTOM|\u03B2");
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
            extWin.Document.RootElement.GetInnerText().ShouldBe("EXT|\u03B2");
        }

        // Direct CatalogExternalResourceResolver also takes the single-slot trailing-entity fast path.
        XmlCatalog directCatalog = XmlCatalog.Parse(
            "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"urn:ext\" uri=\"ext.dtd\"/></catalog>"u8);
        var directResolver = new CatalogExternalResourceResolver(
            directCatalog,
            key => string.Equals(key, "ext.dtd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)"<!ENTITY alpha \"DIRECT\">"u8.ToArray() : null);
        using (DtdInfosetDocument directWin = DtdInfosetReader.Parse(
            "<!DOCTYPE doc SYSTEM \"urn:ext\"><doc>&alpha;|&beta;</doc>",
            new DtdInfosetOptions
            {
                ExternalDtdResolver = directResolver,
                ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalResources = 1, MaxExternalEntityDepth = 1 },
                NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            }))
        {
            directWin.Document.RootElement.GetInnerText().ShouldBe("DIRECT|\u03B2");
        }

        // Opaque custom IXmlExternalResourceResolver (not CatalogJailedDtdResolver or CatalogExternalResourceResolver) also respects precedence via wrapper PE.
        var customResolver = new CustomOpaqueResolver("<!ENTITY alpha \"OPAQUE\">");
        using (DtdInfosetDocument opaqueWin = DtdInfosetReader.Parse(
            "<!DOCTYPE doc SYSTEM \"urn:opaque\"><doc>&alpha;|&beta;</doc>",
            new DtdInfosetOptions
            {
                ExternalDtdResolver = customResolver,
                NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            }))
        {
            opaqueWin.Document.RootElement.GetInnerText().ShouldBe("OPAQUE|\u03B2");
            customResolver.ExternalSubsetRequests.ShouldBe(1);
        }

        // Internal-subset declarations of old predictable PE names cannot hijack opaque wrapper or PE fallback.
        var hijackGuardResolver = new CustomOpaqueResolver("<!ENTITY alpha \"REAL_EXT\">");
        using (DtdInfosetDocument notHijacked = DtdInfosetReader.Parse(
            """
            <!DOCTYPE doc SYSTEM "urn:opaque" [
              <!ENTITY % __stx_dtd_infoset_orig_subset "">
              <!ENTITY % __stx_dtd_infoset_ne_ref "">
            ]>
            <doc>&alpha;|&beta;</doc>
            """,
            new DtdInfosetOptions
            {
                ExternalDtdResolver = hijackGuardResolver,
                NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
            }))
        {
            notHijacked.Document.RootElement.GetInnerText().ShouldBe("REAL_EXT|\u03B2");
            hijackGuardResolver.ExternalSubsetRequests.ShouldBe(1);
        }
    }

    [Test]
    public void NonAsciiTable_WithNonUtf8Dtd_UsesPerInstanceVirtualParameterEntityFallback_AndEbcdicThrows()
    {
        DtdNamedEntityTable nonAscii = DtdNamedEntityTable.Create([new KeyValuePair<string, string>("caf\u00E9", "\u2615")]);
        byte[] latin1Dtd = "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><!ATTLIST doc ok CDATA \"1\">"u8.ToArray();
        CatalogJailedDtdResolver jailed = CatalogJailedDtdResolver.FromInMemoryCatalog(
            "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"urn:l1\" uri=\"l1.dtd\"/></catalog>"u8,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["l1.dtd"] = latin1Dtd });

        var augmenting = new NamedEntityAugmentingResolver(
            jailed,
            nonAscii,
            isStandaloneYes: false,
            documentBaseUri: string.Empty,
            wrappedExternalDoctype: null);

        using Stream appended = NamedEntityAugmentingResolver.CreateAppendedStream(latin1Dtd, nonAscii, augmenting.NeRefPeName);
        using var sr = new StreamReader(appended, Encoding.ASCII);
        string combined = sr.ReadToEnd();
        combined.ShouldContain($"<!ENTITY % {augmenting.NeRefPeName} SYSTEM \"{NamedEntityAugmentingResolver.VirtualSubsetUri}\">",Shouldly.Case.Sensitive);
        combined.ShouldContain($"%{augmenting.NeRefPeName};",Shouldly.Case.Sensitive);

        // Matching per-instance PE request resolves to the in-memory numeric-charref table; wrong name fails closed.
        using XmlExternalResource? matched = augmenting.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalParameterEntity,
            augmenting.NeRefPeName,
            publicId: null,
            NamedEntityAugmentingResolver.VirtualSubsetUri));
        matched.ShouldNotBeNull();
        matched.ResolvedUri.ShouldBe(NamedEntityAugmentingResolver.VirtualSubsetUri);

        var wrongPeEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => augmenting.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalParameterEntity,
            "__stx_dtd_infoset_ne_ref",
            publicId: null,
            NamedEntityAugmentingResolver.VirtualSubsetUri)));
        wrongPeEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);

        // End-to-end Parse with non-ASCII custom table + ISO-8859-1 external DTD (MaxExternalResources = 2, MaxExternalEntityDepth = 2).
        using (DtdInfosetDocument endToEnd = DtdInfosetReader.Parse(
            "<!DOCTYPE doc SYSTEM \"urn:l1\"><doc>&caf\u00E9;</doc>",
            new DtdInfosetOptions
            {
                AllowLatin1AndWindows1252 = true,
                ExternalDtdResolver = jailed,
                ExternalDtdLimits = new XmlExternalDtdLimits { MaxExternalResources = 2, MaxExternalEntityDepth = 2 },
                NamedEntityTable = nonAscii,
            }))
        {
            endToEnd.Document.RootElement.GetInnerText().ShouldBe("\u2615");
        }

        // EBCDIC external DTD signature throws explicitly instead of silently dropping named entities.
        byte[] ebcdicPrefix = [0x4C, 0x6F, 0xA7, 0x94, 0x40];
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            NamedEntityAugmentingResolver.CreateAppendedStream(ebcdicPrefix, nonAscii, augmenting.NeRefPeName));
    }

    [Test]
    public void NamedEntityTable_SupportsEmptyDoctypeAndUtf16Streams()
    {
        var options = new DtdInfosetOptions
        {
            NamedEntityTable = DtdNamedEntityTable.MathMlAndJats,
        };

        using (DtdInfosetDocument emptyDt = DtdInfosetReader.Parse("<!DOCTYPE doc><doc>&Omega;</doc>", options))
        {
            emptyDt.Document.RootElement.GetInnerText().ShouldBe("\u03A9");
        }

        byte[] utf16Bytes = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><doc>&lambda;</doc>")];
        using (var ms = new MemoryStream(utf16Bytes))
        using (DtdInfosetDocument fromUtf16 = DtdInfosetReader.Parse(ms, options))
        {
            fromUtf16.Document.RootElement.GetInnerText().ShouldBe("\u03BB");
        }
    }

    [Test]
    public void Empty_ReturnsSharedZeroEntryTable()
    {
        DtdNamedEntityTable empty = DtdNamedEntityTable.Empty;
        empty.Count.ShouldBe(0);
        empty.Entities.ShouldBeEmpty();
        empty.TryGetValue("nbsp", out _).ShouldBeFalse();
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
