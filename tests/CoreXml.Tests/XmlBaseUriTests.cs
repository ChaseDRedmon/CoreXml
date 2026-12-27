using System.Text;
using CoreXml;
using CoreXml.Dom;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlBaseUriTests
{
    private const string Rfc3986Base = "http://a/b/c/d;p?q";
    // RFC 3986 §5.4.1 Normal Examples
    [TestCase("g:h","g:h")]
    [TestCase("g","http://a/b/c/g")]
    [TestCase("./g","http://a/b/c/g")]
    [TestCase("g/","http://a/b/c/g/")]
    [TestCase("/g","http://a/g")]
    [TestCase("//g","http://g")]
    [TestCase("?y","http://a/b/c/d;p?y")]
    [TestCase("g?y","http://a/b/c/g?y")]
    [TestCase("#s","http://a/b/c/d;p?q#s")]
    [TestCase("g#s","http://a/b/c/g#s")]
    [TestCase("g?y#s","http://a/b/c/g?y#s")]
    [TestCase(";x","http://a/b/c/;x")]
    [TestCase("g;x","http://a/b/c/g;x")]
    [TestCase("g;x?y#s","http://a/b/c/g;x?y#s")]
    [TestCase("","http://a/b/c/d;p?q")]
    [TestCase(".","http://a/b/c/")]
    [TestCase("./","http://a/b/c/")]
    [TestCase("..","http://a/b/")]
    [TestCase("../","http://a/b/")]
    [TestCase("../g","http://a/b/g")]
    [TestCase("../..","http://a/")]
    [TestCase("../../","http://a/")]
    [TestCase("../../g","http://a/g")]
    // RFC 3986 §5.4.2 Abnormal Examples
    [TestCase("../../../g","http://a/g")]
    [TestCase("../../../../g","http://a/g")]
    [TestCase("/./g","http://a/g")]
    [TestCase("/../g","http://a/g")]
    [TestCase("g.","http://a/b/c/g.")]
    [TestCase(".g","http://a/b/c/.g")]
    [TestCase("g..","http://a/b/c/g..")]
    [TestCase("..g","http://a/b/c/..g")]
    [TestCase("./../g","http://a/b/g")]
    [TestCase("./g/.","http://a/b/c/g/")]
    [TestCase("g/./h","http://a/b/c/g/h")]
    [TestCase("g/../h","http://a/b/c/h")]
    [TestCase("g;x=1/./y","http://a/b/c/g;x=1/y")]
    [TestCase("g;x=1/../y","http://a/b/c/y")]
    [TestCase("g?y/./x","http://a/b/c/g?y/./x")]
    [TestCase("g?y/../x","http://a/b/c/g?y/../x")]
    [TestCase("g#s/./x","http://a/b/c/g#s/./x")]
    [TestCase("g#s/../x","http://a/b/c/g#s/../x")]
    [TestCase("http:g","http:g")]
    public void Resolve_MatchesAllRfc3986Section54Vectors(string relative, string expected)
    {
        XmlBaseUri.Resolve(Rfc3986Base, relative).ShouldBe(expected);

        byte[] baseUtf8 = Encoding.UTF8.GetBytes(Rfc3986Base);
        byte[] relUtf8 = Encoding.UTF8.GetBytes(relative);
        Span<byte> dest = stackalloc byte[XmlBaseUri.GetMaxResolvedByteCount(baseUtf8.Length, relUtf8.Length)];
        XmlBaseUri.TryResolve(baseUtf8, relUtf8, dest, out int written).ShouldBeTrue();
        Encoding.UTF8.GetString(dest[..written]).ShouldBe(expected);
    }
    // W3C Canonical XML 1.1 Appendix A modified remove_dot_segments vectors
    [TestCase("no/change","no/change")]
    [TestCase("a/b/c/./../../g","a/g")]
    [TestCase("mid/content=5/../6","mid/6")]
    [TestCase("../a/b","../a/b")]
    [TestCase("a/..","")]
    [TestCase("a/../..","../")]
    [TestCase("a/../../b","../b")]
    [TestCase("..","../")]
    [TestCase("/..","/")]
    [TestCase("/../a","/a")]
    public void RemoveDotSegments_C14n11Mode_MatchesW3cAppendixA(string input, string expected)
    {
        byte[] src = Encoding.UTF8.GetBytes(input);
        Span<byte> dest = stackalloc byte[src.Length + 2];
        int len = XmlBaseUri.RemoveDotSegments(src, dest, preserveLeadingDotDot: true);
        Encoding.UTF8.GetString(dest[..len]).ShouldBe(expected);
    }

    [Test]
    public void JoinC14n11_PreservesRelativeParentAndStripsFragments()
    {
        XmlBaseUri.JoinC14n11("..", "sub/file.xml#frag").ShouldBe("../sub/file.xml");
        XmlBaseUri.JoinC14n11("http://example.org/a/x#old", "b/c#new").ShouldBe("http://example.org/a/b/c");
    }

    [Test]
    public void XmlBaseScope_TracksNestedScopes_Resets_AndStreamsWithUtf8XmlReader()
    {
        using var scope = new XmlBaseScope("http://example.org/docs/index.xml#top");
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/index.xml");
        scope.CurrentDepth.ShouldBe(0);

        scope.PushScope("sub/");
        scope.CurrentDepth.ShouldBe(1);
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/sub/");
        scope.ResolveUri("item.xml").ShouldBe("http://example.org/docs/sub/item.xml");

        scope.PushScope(); // inherits without xml:base
        scope.CurrentDepth.ShouldBe(2);
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/sub/");

        scope.PushScope("../other/page.xml#sec");
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/other/page.xml");
        scope.ResolveUri("img.png").ShouldBe("http://example.org/docs/other/img.png");

        scope.PopScope();
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/sub/");
        scope.PopScope();
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/sub/");
        scope.PopScope();
        scope.CurrentBaseUri.ShouldBe("http://example.org/docs/index.xml");

        scope.Reset("https://cdn.example.net/v1/");
        scope.ResolveUri("asset.xml").ShouldBe("https://cdn.example.net/v1/asset.xml");
    }

    [Test]
    public void XmlDocument_And_XmlElementView_ResolveW3cXmlBaseHierarchy()
    {
        // W3C XML Base Recommendation §3 example
        const string xml = """
            <doc xml:base="http://example.org/today/" xmlns:xlink="http://www.w3.org/1999/xlink">
              <head><title>Virtual Library</title></head>
              <body>
                <paragraph>See <link xlink:href="new.xml">what's new</link>!</paragraph>
                <olist xml:base="/hotpicks/">
                  <item><link xlink:href="pick1.xml">Pick 1</link></item>
                  <item xml:base="sub/dir/"><link xlink:href="../pick2.xml">Pick 2</link></item>
                </olist>
              </body>
            </doc>
            """;

        using var doc = XmlDocument.Parse(xml, new XmlDocumentOptions
        {
            BaseUri = "http://fallback.invalid/root.xml",
        });

        doc.BaseUri.ShouldBe("http://fallback.invalid/root.xml");
        doc.RootElement.ResolveBaseUri().ShouldBe("http://example.org/today/");

        doc.RootElement.TryGetElement("body", out var body).ShouldBeTrue();
        body.TryGetElement("paragraph", out var para).ShouldBeTrue();
        para.TryGetElement("link", out var link1).ShouldBeTrue();
        link1.ResolveUri(link1.GetAttribute("href", "http://www.w3.org/1999/xlink")!).ShouldBe("http://example.org/today/new.xml");

        body.TryGetElement("olist", out var olist).ShouldBeTrue();
        olist.ResolveBaseUri().ShouldBe("http://example.org/hotpicks/");
        var items = olist.EnumerateElements("item").ToArray();
        items.Length.ShouldBe(2);
        items[0].TryGetElement("link", out var pick1).ShouldBeTrue();
        pick1.ResolveUri("pick1.xml").ShouldBe("http://example.org/hotpicks/pick1.xml");

        items[1].TryGetElement("link", out var pick2).ShouldBeTrue();
        pick2.ResolveBaseUri().ShouldBe("http://example.org/hotpicks/sub/dir/");
        pick2.ResolveUri("../pick2.xml").ShouldBe("http://example.org/hotpicks/sub/pick2.xml");
    }
}
