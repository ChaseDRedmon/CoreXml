using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlBaseUriTests
{
    private const string Rfc3986Base = "http://a/b/c/d;p?q";

    [Theory]
    // RFC 3986 §5.4.1 Normal Examples
    [InlineData("g:h", "g:h")]
    [InlineData("g", "http://a/b/c/g")]
    [InlineData("./g", "http://a/b/c/g")]
    [InlineData("g/", "http://a/b/c/g/")]
    [InlineData("/g", "http://a/g")]
    [InlineData("//g", "http://g")]
    [InlineData("?y", "http://a/b/c/d;p?y")]
    [InlineData("g?y", "http://a/b/c/g?y")]
    [InlineData("#s", "http://a/b/c/d;p?q#s")]
    [InlineData("g#s", "http://a/b/c/g#s")]
    [InlineData("g?y#s", "http://a/b/c/g?y#s")]
    [InlineData(";x", "http://a/b/c/;x")]
    [InlineData("g;x", "http://a/b/c/g;x")]
    [InlineData("g;x?y#s", "http://a/b/c/g;x?y#s")]
    [InlineData("", "http://a/b/c/d;p?q")]
    [InlineData(".", "http://a/b/c/")]
    [InlineData("./", "http://a/b/c/")]
    [InlineData("..", "http://a/b/")]
    [InlineData("../", "http://a/b/")]
    [InlineData("../g", "http://a/b/g")]
    [InlineData("../..", "http://a/")]
    [InlineData("../../", "http://a/")]
    [InlineData("../../g", "http://a/g")]
    // RFC 3986 §5.4.2 Abnormal Examples
    [InlineData("../../../g", "http://a/g")]
    [InlineData("../../../../g", "http://a/g")]
    [InlineData("/./g", "http://a/g")]
    [InlineData("/../g", "http://a/g")]
    [InlineData("g.", "http://a/b/c/g.")]
    [InlineData(".g", "http://a/b/c/.g")]
    [InlineData("g..", "http://a/b/c/g..")]
    [InlineData("..g", "http://a/b/c/..g")]
    [InlineData("./../g", "http://a/b/g")]
    [InlineData("./g/.", "http://a/b/c/g/")]
    [InlineData("g/./h", "http://a/b/c/g/h")]
    [InlineData("g/../h", "http://a/b/c/h")]
    [InlineData("g;x=1/./y", "http://a/b/c/g;x=1/y")]
    [InlineData("g;x=1/../y", "http://a/b/c/y")]
    [InlineData("g?y/./x", "http://a/b/c/g?y/./x")]
    [InlineData("g?y/../x", "http://a/b/c/g?y/../x")]
    [InlineData("g#s/./x", "http://a/b/c/g#s/./x")]
    [InlineData("g#s/../x", "http://a/b/c/g#s/../x")]
    [InlineData("http:g", "http:g")]
    public void Resolve_MatchesAllRfc3986Section54Vectors(string relative, string expected)
    {
        Assert.Equal(expected, XmlBaseUri.Resolve(Rfc3986Base, relative));

        byte[] baseUtf8 = Encoding.UTF8.GetBytes(Rfc3986Base);
        byte[] relUtf8 = Encoding.UTF8.GetBytes(relative);
        Span<byte> dest = stackalloc byte[XmlBaseUri.GetMaxResolvedByteCount(baseUtf8.Length, relUtf8.Length)];
        Assert.True(XmlBaseUri.TryResolve(baseUtf8, relUtf8, dest, out int written));
        Assert.Equal(expected, Encoding.UTF8.GetString(dest[..written]));
    }

    [Theory]
    // W3C Canonical XML 1.1 Appendix A modified remove_dot_segments vectors
    [InlineData("no/change", "no/change")]
    [InlineData("a/b/c/./../../g", "a/g")]
    [InlineData("mid/content=5/../6", "mid/6")]
    [InlineData("../a/b", "../a/b")]
    [InlineData("a/..", "")]
    [InlineData("a/../..", "../")]
    [InlineData("a/../../b", "../b")]
    [InlineData("..", "../")]
    [InlineData("/..", "/")]
    [InlineData("/../a", "/a")]
    public void RemoveDotSegments_C14n11Mode_MatchesW3cAppendixA(string input, string expected)
    {
        byte[] src = Encoding.UTF8.GetBytes(input);
        Span<byte> dest = stackalloc byte[src.Length + 2];
        int len = XmlBaseUri.RemoveDotSegments(src, dest, preserveLeadingDotDot: true);
        Assert.Equal(expected, Encoding.UTF8.GetString(dest[..len]));
    }

    [Fact]
    public void JoinC14n11_PreservesRelativeParentAndStripsFragments()
    {
        Assert.Equal("../sub/file.xml", XmlBaseUri.JoinC14n11("..", "sub/file.xml#frag"));
        Assert.Equal("http://example.org/a/b/c", XmlBaseUri.JoinC14n11("http://example.org/a/x#old", "b/c#new"));
    }

    [Fact]
    public void XmlBaseScope_TracksNestedScopes_Resets_AndStreamsWithUtf8XmlReader()
    {
        using var scope = new XmlBaseScope("http://example.org/docs/index.xml#top");
        Assert.Equal("http://example.org/docs/index.xml", scope.CurrentBaseUri);
        Assert.Equal(0, scope.CurrentDepth);

        scope.PushScope("sub/");
        Assert.Equal(1, scope.CurrentDepth);
        Assert.Equal("http://example.org/docs/sub/", scope.CurrentBaseUri);
        Assert.Equal("http://example.org/docs/sub/item.xml", scope.ResolveUri("item.xml"));

        scope.PushScope(); // inherits without xml:base
        Assert.Equal(2, scope.CurrentDepth);
        Assert.Equal("http://example.org/docs/sub/", scope.CurrentBaseUri);

        scope.PushScope("../other/page.xml#sec");
        Assert.Equal("http://example.org/docs/other/page.xml", scope.CurrentBaseUri);
        Assert.Equal("http://example.org/docs/other/img.png", scope.ResolveUri("img.png"));

        scope.PopScope();
        Assert.Equal("http://example.org/docs/sub/", scope.CurrentBaseUri);
        scope.PopScope();
        Assert.Equal("http://example.org/docs/sub/", scope.CurrentBaseUri);
        scope.PopScope();
        Assert.Equal("http://example.org/docs/index.xml", scope.CurrentBaseUri);

        scope.Reset("https://cdn.example.net/v1/");
        Assert.Equal("https://cdn.example.net/v1/asset.xml", scope.ResolveUri("asset.xml"));
    }

    [Fact]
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

        Assert.Equal("http://fallback.invalid/root.xml", doc.BaseUri);
        Assert.Equal("http://example.org/today/", doc.RootElement.ResolveBaseUri());

        Assert.True(doc.RootElement.TryGetElement("body", out var body));
        Assert.True(body.TryGetElement("paragraph", out var para));
        Assert.True(para.TryGetElement("link", out var link1));
        Assert.Equal("http://example.org/today/new.xml", link1.ResolveUri(link1.GetAttribute("href", "http://www.w3.org/1999/xlink")!));

        Assert.True(body.TryGetElement("olist", out var olist));
        Assert.Equal("http://example.org/hotpicks/", olist.ResolveBaseUri());
        var items = olist.EnumerateElements("item").ToArray();
        Assert.Equal(2, items.Length);
        Assert.True(items[0].TryGetElement("link", out var pick1));
        Assert.Equal("http://example.org/hotpicks/pick1.xml", pick1.ResolveUri("pick1.xml"));

        Assert.True(items[1].TryGetElement("link", out var pick2));
        Assert.Equal("http://example.org/hotpicks/sub/dir/", pick2.ResolveBaseUri());
        Assert.Equal("http://example.org/hotpicks/sub/pick2.xml", pick2.ResolveUri("../pick2.xml"));
    }
}
