using System.Globalization;
using System.Text;
using System.Text.Xml.Catalogs;
using Xunit;

namespace SystemTextXml.Catalogs.Tests;

public sealed class CatalogConformanceTests
{
    [Fact]
    public void AllEntryTypes_ExactPrecedence_AndRewriteSuffix()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="-//OASIS//DTD XML Catalogs V1.1//EN" uri="dtd/catalog.dtd"/>
              <system systemId="http://example.invalid/exact.xsd" uri="xsd/exact.xsd"/>
              <rewriteSystem systemIdStartString="http://example.invalid/" rewritePrefix="sys-short/"/>
              <rewriteSystem systemIdStartString="http://example.invalid/v2/" rewritePrefix="sys-v2/"/>
              <systemSuffix systemIdSuffix="common.xsd" uri="xsd/common-short.xsd"/>
              <systemSuffix systemIdSuffix="v2/common.xsd" uri="xsd/common-v2.xsd"/>
              <uri name="http://example.invalid/ns/exact" uri="ns/exact.xsd"/>
              <rewriteURI uriStartString="http://example.invalid/ns/" rewritePrefix="ns-short/"/>
              <rewriteURI uriStartString="http://example.invalid/ns/sub/" rewritePrefix="ns-sub/"/>
              <uriSuffix uriSuffix="types.xsd" uri="ns/types-short.xsd"/>
              <uriSuffix uriSuffix="sub/types.xsd" uri="ns/types-sub.xsd"/>
            </catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(xml);
        Assert.Equal(11, catalog.EntryCount);
        Assert.Equal(XmlCatalogPrefer.Public, catalog.DefaultPrefer);

        Assert.True(catalog.TryResolvePublic("-//OASIS//DTD XML Catalogs V1.1//EN", out string? pub));
        Assert.Equal("dtd/catalog.dtd", pub);

        // Exact system match beats rewriteSystem and systemSuffix
        Assert.True(catalog.TryResolveSystem("http://example.invalid/exact.xsd", out string? sysExact));
        Assert.Equal("xsd/exact.xsd", sysExact);

        // Longest rewriteSystem prefix wins
        Assert.True(catalog.TryResolveSystem("http://example.invalid/v2/order.xsd", out string? sysRewriteLong));
        Assert.Equal("sys-v2/order.xsd", sysRewriteLong);

        Assert.True(catalog.TryResolveSystem("http://example.invalid/v1/order.xsd", out string? sysRewriteShort));
        Assert.Equal("sys-short/v1/order.xsd", sysRewriteShort);

        // Longest systemSuffix wins when no rewrite matches
        Assert.True(catalog.TryResolveSystem("https://other.invalid/v2/common.xsd", out string? sysSuffixLong));
        Assert.Equal("xsd/common-v2.xsd", sysSuffixLong);

        Assert.True(catalog.TryResolveSystem("https://other.invalid/v1/common.xsd", out string? sysSuffixShort));
        Assert.Equal("xsd/common-short.xsd", sysSuffixShort);

        // Exact uri match beats rewriteURI and uriSuffix
        Assert.True(catalog.TryResolveUri("http://example.invalid/ns/exact", out string? uriExact));
        Assert.Equal("ns/exact.xsd", uriExact);

        // Longest rewriteURI prefix wins
        Assert.True(catalog.TryResolveUri("http://example.invalid/ns/sub/a.xsd", out string? uriRewriteLong));
        Assert.Equal("ns-sub/a.xsd", uriRewriteLong);

        Assert.True(catalog.TryResolveUri("http://example.invalid/ns/a.xsd", out string? uriRewriteShort));
        Assert.Equal("ns-short/a.xsd", uriRewriteShort);

        // Longest uriSuffix wins
        Assert.True(catalog.TryResolveUri("urn:other:sub/types.xsd", out string? uriSuffixLong));
        Assert.Equal("ns/types-sub.xsd", uriSuffixLong);

        Assert.True(catalog.TryResolveUri("urn:other:types.xsd", out string? uriSuffixShort));
        Assert.Equal("ns/types-short.xsd", uriSuffixShort);
    }

    [Fact]
    public void Group_XmlBase_AndPrefer_Inheritance()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="system" xml:base="base/">
              <public publicId="-//Test//SysOnly//EN" uri="sys-only.dtd"/>
              <group prefer="public" xml:base="nested/">
                <public publicId="-//Test//PubPref//EN" uri="pub-pref.dtd"/>
                <group xml:base="deep/">
                  <system systemId="http://example.invalid/deep.xsd" uri="deep.xsd"/>
                  <uri name="urn:deep:up" uri="../up.xsd"/>
                </group>
              </group>
              <public publicId="-//Test//BackToSys//EN" uri="back.dtd"/>
            </catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(xml);

        // Without systemId, prefer="system" public entries DO match
        Assert.True(catalog.TryResolvePublic("-//Test//SysOnly//EN", out string? sysOnly));
        Assert.Equal("base/sys-only.dtd", sysOnly);

        // With systemId, prefer="system" public entries MUST NOT match
        Assert.False(catalog.TryResolveExternal("-//Test//SysOnly//EN", "http://example.invalid/missing.dtd", out _));
        Assert.False(catalog.TryResolveExternal("-//Test//BackToSys//EN", "http://example.invalid/missing.dtd", out _));

        // With systemId, prefer="public" group entries DO match when systemId has no match
        Assert.True(catalog.TryResolveExternal("-//Test//PubPref//EN", "http://example.invalid/missing.dtd", out string? pubPref));
        Assert.Equal("base/nested/pub-pref.dtd", pubPref);

        // Nested xml:base inheritance and relative .. normalization within catalog scope
        Assert.True(catalog.TryResolveSystem("http://example.invalid/deep.xsd", out string? deep));
        Assert.Equal("base/nested/deep/deep.xsd", deep);

        Assert.True(catalog.TryResolveUri("urn:deep:up", out string? up));
        Assert.Equal("base/nested/up.xsd", up);
    }

    [Fact]
    public void PublicIdNormalization_AndUrnPublicIdUnwrapping()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="  -//OASIS//DTD   DocBook XML&#x09;V4.5//EN&#x0A;  " uri="docbook.dtd"/>
              <public publicId="+//IDN example.com//DTD Test::Sub +1//EN" uri="special.dtd"/>
            </catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(xml);

        // Public ID whitespace normalization
        Assert.True(catalog.TryResolvePublic("-//OASIS//DTD DocBook XML V4.5//EN", out string? normalized));
        Assert.Equal("docbook.dtd", normalized);
        Assert.True(catalog.TryResolvePublic("\t\n-//OASIS//DTD  \r\n DocBook\tXML   V4.5//EN  ", out string? normalized2));
        Assert.Equal("docbook.dtd", normalized2);

        // urn:publicid: unwrapping per OASIS XML Catalogs 1.1 §6.4 / RFC 3151
        Assert.True(catalog.TryResolveSystem("urn:publicid:-:OASIS:DTD+DocBook+XML+V4.5:EN", out string? unwrappedSys));
        Assert.Equal("docbook.dtd", unwrappedSys);

        Assert.True(catalog.TryResolveUri("urn:publicid:%2B:IDN+example.com:DTD+Test;Sub+%2B1:EN", out string? unwrappedSpecial));
        Assert.Equal("special.dtd", unwrappedSpecial);

        // When systemId is urn:publicid: and publicId is also provided, §7.1.2 discards systemId and uses publicId.
        Assert.True(catalog.TryResolveExternal(
            "-//OASIS//DTD DocBook XML V4.5//EN",
            "urn:publicid:-:OTHER:DTD+Ignored:EN",
            out string? fromPub));
        Assert.Equal("docbook.dtd", fromPub);
    }

    [Fact]
    public void Delegate_Precedence_AndNextCatalogFallback()
    {
        var files = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["del-long.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <system systemId="http://example.invalid/ns/sub/item.xsd" uri="sub-item.xsd"/>
                  <uri name="http://example.invalid/ns/sub/u" uri="sub-u.xsd"/>
                </catalog>
                """),
            ["del-short.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <system systemId="http://example.invalid/ns/other.xsd" uri="short-other.xsd"/>
                </catalog>
                """),
            ["del-pub.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <public publicId="-//Acme//DTD Widget//EN" uri="widget.dtd"/>
                </catalog>
                """),
            ["next.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <system systemId="http://fallback.invalid/f.xsd" uri="fallback.xsd"/>
                  <system systemId="http://example.invalid/ns/sub/suppressed.xsd" uri="should-not-hit.xsd"/>
                </catalog>
                """),
        };

        const string rootXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <delegateSystem systemIdStartString="http://example.invalid/ns/" catalog="del-short.xml"/>
              <delegateSystem systemIdStartString="http://example.invalid/ns/sub/" catalog="del-long.xml"/>
              <delegateURI uriStartString="http://example.invalid/ns/sub/" catalog="del-long.xml"/>
              <delegatePublic publicIdStartString="-//Acme//" catalog="del-pub.xml"/>
              <nextCatalog catalog="next.xml"/>
            </catalog>
            """;

        XmlCatalog root = XmlCatalog.Parse(
            Encoding.UTF8.GetBytes(rootXml),
            new XmlCatalogOptions(),
            baseUri: "root.xml",
            externalCatalogLoader: key => files.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);

        // Longest delegateSystem prefix wins
        Assert.True(root.TryResolveSystem("http://example.invalid/ns/sub/item.xsd", out string? subItem));
        Assert.Equal("sub-item.xsd", subItem);

        // Falls back to shorter matching delegateSystem when longer doesn't contain the entry
        Assert.True(root.TryResolveSystem("http://example.invalid/ns/other.xsd", out string? other));
        Assert.Equal("short-other.xsd", other);

        // Per OASIS §7.1.2, when a delegateSystem matches, nextCatalog in current catalog MUST NOT be consulted
        Assert.False(root.TryResolveSystem("http://example.invalid/ns/sub/suppressed.xsd", out _));

        // delegateURI and delegatePublic
        Assert.True(root.TryResolveUri("http://example.invalid/ns/sub/u", out string? subU));
        Assert.Equal("sub-u.xsd", subU);
        Assert.True(root.TryResolvePublic("-//Acme//DTD Widget//EN", out string? widget));
        Assert.Equal("widget.dtd", widget);

        // Non-matching entries fall through to nextCatalog
        Assert.True(root.TryResolveSystem("http://fallback.invalid/f.xsd", out string? fallback));
        Assert.Equal("fallback.xsd", fallback);
    }

    [Fact]
    public void ForeignNamespaceElements_AreIgnored_AndStreamAndEmptyWork()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" xmlns:ext="urn:other:ext">
              <ext:comment><ext:nested/></ext:comment>
              <uri name="urn:test:a" uri="a.xsd"/>
            </catalog>
            """;

        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        XmlCatalog catalog = XmlCatalog.Parse(ms);
        Assert.Equal(1, catalog.EntryCount);
        Assert.True(catalog.TryResolveUri("urn:test:a", out string? a));
        Assert.Equal("a.xsd", a);

        Assert.Equal(0, XmlCatalog.Empty.EntryCount);
        Assert.False(XmlCatalog.Empty.TryResolveUri("urn:test:a", out _));
    }

    [Fact]
    public void WarmLookups_AllocateZeroBytes()
    {
        var sb = new StringBuilder();
        sb.Append("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\" prefer=\"public\">");
        for (int i = 0; i < 500; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<public publicId=\"-//Bench//Item {i}//EN\" uri=\"pub/{i}.dtd\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<system systemId=\"http://example.invalid/sys/{i}.xsd\" uri=\"sys/{i}.xsd\"/>");
            sb.Append(CultureInfo.InvariantCulture, $"<uri name=\"http://example.invalid/uri/{i}\" uri=\"uri/{i}.xsd\"/>");
        }
        sb.Append("<uriSuffix uriSuffix=\"tail/common.xsd\" uri=\"common.xsd\"/>");
        sb.Append("</catalog>");

        XmlCatalog catalog = XmlCatalog.Parse(sb.ToString());

        const string pubKey = "-//Bench//Item 250//EN";
        const string unnormPubKey = "  -//Bench//Item\t250//EN  ";
        const string urnPubKey = "urn:publicid:-:Bench:Item+250:EN";
        const string sysKey = "http://example.invalid/sys/250.xsd";
        const string uriKey = "http://example.invalid/uri/250";
        const string suffixKey = "urn:other:tail/common.xsd";

        // Warm up JIT and caches
        for (int i = 0; i < 100; i++)
        {
            _ = catalog.TryResolvePublic(pubKey, out _);
            _ = catalog.TryResolvePublic(unnormPubKey, out _);
            _ = catalog.TryResolveSystem(urnPubKey, out _);
            _ = catalog.TryResolveSystem(sysKey, out _);
            _ = catalog.TryResolveUri(uriKey, out _);
            _ = catalog.TryResolveUri(suffixKey, out _);
            _ = catalog.TryResolveExternal(pubKey, sysKey, out _);
            _ = catalog.TryResolveUri(uriKey.AsSpan(), out _);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Assert.True(catalog.TryResolvePublic(pubKey, out _));
            Assert.True(catalog.TryResolvePublic(unnormPubKey, out _));
            Assert.True(catalog.TryResolveSystem(urnPubKey, out _));
            Assert.True(catalog.TryResolveSystem(sysKey, out _));
            Assert.True(catalog.TryResolveUri(uriKey, out _));
            Assert.True(catalog.TryResolveUri(suffixKey, out _));
            Assert.True(catalog.TryResolveExternal(pubKey, sysKey, out _));
            Assert.True(catalog.TryResolveUri(uriKey.AsSpan(), out _));
        }
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(0, after - before);
    }
}
