using System.Globalization;
using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Catalogs.Tests;

public sealed class CatalogConformanceTests
{
    [Test]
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
        catalog.EntryCount.ShouldBe(11);
        catalog.DefaultPrefer.ShouldBe(XmlCatalogPrefer.Public);

        catalog.TryResolvePublic("-//OASIS//DTD XML Catalogs V1.1//EN", out string? pub).ShouldBeTrue();
        pub.ShouldBe("dtd/catalog.dtd");

        // Exact system match beats rewriteSystem and systemSuffix
        catalog.TryResolveSystem("http://example.invalid/exact.xsd", out string? sysExact).ShouldBeTrue();
        sysExact.ShouldBe("xsd/exact.xsd");

        // Longest rewriteSystem prefix wins
        catalog.TryResolveSystem("http://example.invalid/v2/order.xsd", out string? sysRewriteLong).ShouldBeTrue();
        sysRewriteLong.ShouldBe("sys-v2/order.xsd");

        catalog.TryResolveSystem("http://example.invalid/v1/order.xsd", out string? sysRewriteShort).ShouldBeTrue();
        sysRewriteShort.ShouldBe("sys-short/v1/order.xsd");

        // Longest systemSuffix wins when no rewrite matches
        catalog.TryResolveSystem("https://other.invalid/v2/common.xsd", out string? sysSuffixLong).ShouldBeTrue();
        sysSuffixLong.ShouldBe("xsd/common-v2.xsd");

        catalog.TryResolveSystem("https://other.invalid/v1/common.xsd", out string? sysSuffixShort).ShouldBeTrue();
        sysSuffixShort.ShouldBe("xsd/common-short.xsd");

        // Exact uri match beats rewriteURI and uriSuffix
        catalog.TryResolveUri("http://example.invalid/ns/exact", out string? uriExact).ShouldBeTrue();
        uriExact.ShouldBe("ns/exact.xsd");

        // Longest rewriteURI prefix wins
        catalog.TryResolveUri("http://example.invalid/ns/sub/a.xsd", out string? uriRewriteLong).ShouldBeTrue();
        uriRewriteLong.ShouldBe("ns-sub/a.xsd");

        catalog.TryResolveUri("http://example.invalid/ns/a.xsd", out string? uriRewriteShort).ShouldBeTrue();
        uriRewriteShort.ShouldBe("ns-short/a.xsd");

        // Longest uriSuffix wins
        catalog.TryResolveUri("urn:other:sub/types.xsd", out string? uriSuffixLong).ShouldBeTrue();
        uriSuffixLong.ShouldBe("ns/types-sub.xsd");

        catalog.TryResolveUri("urn:other:types.xsd", out string? uriSuffixShort).ShouldBeTrue();
        uriSuffixShort.ShouldBe("ns/types-short.xsd");
    }

    [Test]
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
        catalog.TryResolvePublic("-//Test//SysOnly//EN", out string? sysOnly).ShouldBeTrue();
        sysOnly.ShouldBe("base/sys-only.dtd");

        // With systemId, prefer="system" public entries MUST NOT match
        catalog.TryResolveExternal("-//Test//SysOnly//EN", "http://example.invalid/missing.dtd", out _).ShouldBeFalse();
        catalog.TryResolveExternal("-//Test//BackToSys//EN", "http://example.invalid/missing.dtd", out _).ShouldBeFalse();

        // With systemId, prefer="public" group entries DO match when systemId has no match
        catalog.TryResolveExternal("-//Test//PubPref//EN", "http://example.invalid/missing.dtd", out string? pubPref).ShouldBeTrue();
        pubPref.ShouldBe("base/nested/pub-pref.dtd");

        // Nested xml:base inheritance and relative .. normalization within catalog scope
        catalog.TryResolveSystem("http://example.invalid/deep.xsd", out string? deep).ShouldBeTrue();
        deep.ShouldBe("base/nested/deep/deep.xsd");

        catalog.TryResolveUri("urn:deep:up", out string? up).ShouldBeTrue();
        up.ShouldBe("base/nested/up.xsd");
    }

    [Test]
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
        catalog.TryResolvePublic("-//OASIS//DTD DocBook XML V4.5//EN", out string? normalized).ShouldBeTrue();
        normalized.ShouldBe("docbook.dtd");
        catalog.TryResolvePublic("\t\n-//OASIS//DTD  \r\n DocBook\tXML   V4.5//EN  ", out string? normalized2).ShouldBeTrue();
        normalized2.ShouldBe("docbook.dtd");

        // urn:publicid: unwrapping per OASIS XML Catalogs 1.1 §6.4 / RFC 3151
        catalog.TryResolveSystem("urn:publicid:-:OASIS:DTD+DocBook+XML+V4.5:EN", out string? unwrappedSys).ShouldBeTrue();
        unwrappedSys.ShouldBe("docbook.dtd");

        catalog.TryResolveUri("urn:publicid:%2B:IDN+example.com:DTD+Test;Sub+%2B1:EN", out string? unwrappedSpecial).ShouldBeTrue();
        unwrappedSpecial.ShouldBe("special.dtd");

        // When systemId is urn:publicid: and publicId is also provided, §7.1.2 discards systemId and uses publicId.
        catalog.TryResolveExternal(
            "-//OASIS//DTD DocBook XML V4.5//EN",
            "urn:publicid:-:OTHER:DTD+Ignored:EN",
            out string? fromPub).ShouldBeTrue();
        fromPub.ShouldBe("docbook.dtd");
    }

    [Test]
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
        root.TryResolveSystem("http://example.invalid/ns/sub/item.xsd", out string? subItem).ShouldBeTrue();
        subItem.ShouldBe("sub-item.xsd");

        // Falls back to shorter matching delegateSystem when longer doesn't contain the entry
        root.TryResolveSystem("http://example.invalid/ns/other.xsd", out string? other).ShouldBeTrue();
        other.ShouldBe("short-other.xsd");

        // Per OASIS §7.1.2, when a delegateSystem matches, nextCatalog in current catalog MUST NOT be consulted
        root.TryResolveSystem("http://example.invalid/ns/sub/suppressed.xsd", out _).ShouldBeFalse();

        // delegateURI and delegatePublic
        root.TryResolveUri("http://example.invalid/ns/sub/u", out string? subU).ShouldBeTrue();
        subU.ShouldBe("sub-u.xsd");
        root.TryResolvePublic("-//Acme//DTD Widget//EN", out string? widget).ShouldBeTrue();
        widget.ShouldBe("widget.dtd");

        // Non-matching entries fall through to nextCatalog
        root.TryResolveSystem("http://fallback.invalid/f.xsd", out string? fallback).ShouldBeTrue();
        fallback.ShouldBe("fallback.xsd");
    }

    [Test]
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
        catalog.EntryCount.ShouldBe(1);
        catalog.TryResolveUri("urn:test:a", out string? a).ShouldBeTrue();
        a.ShouldBe("a.xsd");

        XmlCatalog.Empty.EntryCount.ShouldBe(0);
        XmlCatalog.Empty.TryResolveUri("urn:test:a", out _).ShouldBeFalse();
    }

    [Test]
    [NonParallelizable]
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

        long minAllocated = long.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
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
                catalog.TryResolvePublic(pubKey, out _).ShouldBeTrue();
                catalog.TryResolvePublic(unnormPubKey, out _).ShouldBeTrue();
                catalog.TryResolveSystem(urnPubKey, out _).ShouldBeTrue();
                catalog.TryResolveSystem(sysKey, out _).ShouldBeTrue();
                catalog.TryResolveUri(uriKey, out _).ShouldBeTrue();
                catalog.TryResolveUri(suffixKey, out _).ShouldBeTrue();
                catalog.TryResolveExternal(pubKey, sysKey, out _).ShouldBeTrue();
                catalog.TryResolveUri(uriKey.AsSpan(), out _).ShouldBeTrue();
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated < minAllocated)
                minAllocated = allocated;
            if (minAllocated == 0)
                break;
        }

        minAllocated.ShouldBe(0);
    }
}
