using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8XmlDocumentTests
{
    [Fact]
    public void Views_use_expanded_names_and_only_return_direct_children()
    {
        using var doc = XmlDocument.Parse(
            "<r xmlns='urn:root' id='root'><p:a p:id='A&amp;B' id='' xmlns:p='urn:leaf'><deep/></p:a><b xmlns=''/><c/></r>"u8);
        XmlElementView root = doc.RootElement;
        Assert.Equal("urn:root", root.NamespaceUri);
        Assert.Equal("root", root.GetAttribute("id"));
        Assert.Null(root.GetAttribute("id", "urn:root"));
        XmlElementView[] children = root.EnumerateElements().ToArray();
        Assert.Equal(new[] { "a", "b", "c" }, children.Select(c => c.LocalName), StringComparer.Ordinal);
        Assert.Equal("p", children[0].Prefix);
        Assert.Equal("urn:leaf", children[0].NamespaceUri);
        Assert.Equal("A&B", children[0].GetAttribute("id", "urn:leaf"));
        Assert.Equal("", children[0].GetAttribute("id"));
        Assert.Equal("urn:root", Assert.Single(children[0].EnumerateElements()).NamespaceUri);
        Assert.Equal("", children[1].NamespaceUri);
        Assert.Equal("urn:root", children[2].NamespaceUri);
    }

    [Fact]
    public void Raw_subtree_owns_its_bytes_and_excludes_the_prolog_epilog_and_siblings()
    {
        const string subtree = "<p:x a='&#65;'  >a\r\n<!--discard--><?pi discard?><z />b</p:x>";
        const string root = "<r xmlns:p='urn:leaf'>" + subtree + "<y/></r>";
        byte[] bytes = Encoding.UTF8.GetBytes("\uFEFF<?xml version='1.0'?>\n" + root + "<?done?>");
        using var doc = XmlDocument.Parse(bytes, new Utf8XmlReaderOptions { SkipComments = true, SkipProcessingInstructions = true });
        Array.Clear(bytes);
        XmlElementView first = doc.RootElement.EnumerateElements().First();
        Assert.Equal(root, Raw(doc.RootElement));
        Assert.Equal(subtree, Raw(first));
        Assert.Equal("<z />", Raw(Assert.Single(first.EnumerateElements())));
        Assert.Equal("<y/>", Raw(doc.RootElement.EnumerateElements().Last()));
        Assert.Equal("a\nb", first.GetInnerText());
        Assert.Equal("A", first.GetAttribute("a"));
        var replay = ParseWritten(first);
        Assert.Equal(XName.Get("x", "urn:leaf"), replay.Name);
        Assert.Equal("a\nb", replay.Value);
        Assert.Empty(replay.Nodes().OfType<XComment>());
        Assert.Empty(replay.Nodes().OfType<XProcessingInstruction>());
        Span<byte> tooShort = stackalloc byte[1] { 0x42 };
        Assert.False(first.TryCopyRawUtf8(tooShort, out int written));
        Assert.Equal(0, written);
        Assert.Equal(0x42, tooShort[0]);
    }

    [Fact]
    public void Mixed_content_matches_a_separate_reader_and_replays_lexical_events()
    {
        const string xml = "<r>A&amp;B<!--comment--><b><![CDATA[<body>&]]></b><?pi value?>\r\n&#x1F603; tail</r>";
        using var doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml));
        var expected = XElement.Parse(xml, LoadOptions.PreserveWhitespace);
        Assert.Equal(expected.Value, doc.RootElement.GetInnerText());
        var output = ParseWritten(doc.RootElement);
        Assert.Equal(expected.Value, output.Value);
        Assert.Equal("comment", Assert.Single(output.Nodes().OfType<XComment>()).Value);
        Assert.IsType<XCData>(Assert.Single(Assert.Single(output.Elements()).Nodes()));
        Assert.Equal("value", Assert.Single(output.Nodes().OfType<XProcessingInstruction>()).Data);
    }

    [Fact]
    public void Replay_preserves_inherited_shadowed_and_value_only_bindings()
    {
        using var doc = XmlDocument.Parse(
            "<outer xmlns='urn:one' xmlns:p='urn:old' xmlns:q='urn:q'><mid xmlns:p='urn:new'><p:x v='q:T'><y/></p:x></mid></outer>"u8);
        XmlElementView child = Assert.Single(Assert.Single(doc.RootElement.EnumerateElements()).EnumerateElements());
        var output = ParseWritten(child);
        Assert.Equal(XName.Get("x", "urn:new"), output.Name);
        Assert.Equal("urn:q", output.GetNamespaceOfPrefix("q")?.NamespaceName);
        Assert.Equal(XName.Get("y", "urn:one"), Assert.Single(output.Elements()).Name);
    }

    [Fact]
    public void Replay_below_a_foreign_default_namespace_resets_unqualified_names()
    {
        using var doc = XmlDocument.Parse("<plain><item/></plain>"u8);
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });
        writer.StartElement("wrapper");
        writer.Attribute("xmlns", "urn:host");
        doc.RootElement.WriteTo(writer);
        writer.EndElement();
        writer.Complete();
        var root = XElement.Parse(Encoding.UTF8.GetString(buffer.WrittenSpan));
        Assert.Equal(XName.Get("wrapper", "urn:host"), root.Name);
        Assert.Equal(XName.Get("plain"), Assert.Single(root.Elements()).Name);
        Assert.Equal(XName.Get("item"), Assert.Single(root.Elements().Elements()).Name);
    }

    [Fact]
    public void Index_growth_and_long_escaped_text_do_not_lose_order()
    {
        string encoded = string.Concat(Enumerable.Repeat("&amp;β", 150));
        string xml = "<r>" + string.Concat(Enumerable.Range(0, 80).Select(i => FormattableString.Invariant($"<i n='{i}'>{encoded}</i>"))) + "</r>";
        using var doc = XmlDocument.Parse(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(80, doc.RootElement.EnumerateElements().Count());
        Assert.Equal("79", doc.RootElement.EnumerateElements().Last().GetAttribute("n"));
        Assert.Equal(XElement.Parse(xml).Value, doc.RootElement.GetInnerText());
    }

    [Fact]
    public void Disposal_invalidates_views_and_lazy_enumeration_but_not_copies()
    {
        var doc = XmlDocument.Parse("<r><c/></r>"u8);
        XmlElementView root = doc.RootElement;
        var children = root.EnumerateElements();
        var child = Assert.Single(children);
        string copy = Raw(child);
        doc.Dispose();
        doc.Dispose();
        Assert.Throws<ObjectDisposedException>(() => doc.RootElement);
        Assert.Throws<ObjectDisposedException>(() => child.LocalName);
        Assert.Throws<ObjectDisposedException>(() => child.GetInnerText());
        Assert.Throws<ObjectDisposedException>(() => Raw(child));
        Assert.Throws<ObjectDisposedException>(() => children.ToArray());
        Assert.Equal("<c/>", copy);
        Assert.Throws<InvalidOperationException>(() => default(XmlElementView).LocalName);
    }

    [Theory]
    [InlineData("<p:root/>")]
    [InlineData("<r xmlns:a='urn:x' xmlns:b='urn:x' a:i='1' b:i='2'/>")]
    [InlineData("<r xmlns:xml='urn:not-xml'/>")]
    [InlineData("<r xmlns:p=''/>")]
    [InlineData("<r><child></r>")]
    [InlineData("<r/><extra/>")]
    [InlineData("<r/>trailing")]
    public void Rejects_malformed_documents_and_invalid_namespace_bindings(string xml) =>
        Assert.Throws<FormatException>(() => XmlDocument.Parse(Encoding.UTF8.GetBytes(xml)));

    [Fact]
    public void Honors_reader_and_document_limits()
    {
        Assert.Throws<InvalidOperationException>(() => XmlDocument.Parse("<r><x/></r>"u8, new Utf8XmlReaderOptions { MaxDepth = 1 }));
        Assert.Throws<InvalidOperationException>(() => XmlDocument.Parse("<r x='1'/>"u8, new Utf8XmlReaderOptions { MaxAttributes = 0 }));
        Assert.Throws<InvalidOperationException>(() => XmlDocument.Parse("<long/>"u8, new Utf8XmlReaderOptions { MaxNameLength = 2 }));
        Assert.Throws<InvalidOperationException>(() => XmlDocument.Parse("<r/> "u8, maxDocumentBytes: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => XmlDocument.Parse("<r/>"u8, maxDocumentBytes: 0));
        using var exact = XmlDocument.Parse("<r/>"u8, maxDocumentBytes: 4);
        Assert.Equal("r", exact.RootElement.LocalName);
    }

    [Fact]
    public void Reader_edition_controls_supplementary_element_names()
    {
        using var fifth = XmlDocument.Parse("<\U00010000/>"u8);
        Assert.Equal("\U00010000", fifth.RootElement.LocalName);
        var fourth = new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth };
        Assert.Throws<FormatException>(() => XmlDocument.Parse("<\U00010000/>"u8, fourth));
        using var common = XmlDocument.Parse("<shared/>"u8, fourth);
        Assert.Equal("shared", common.RootElement.LocalName);
    }

    private static string Raw(XmlElementView view)
    {
        byte[] data = new byte[view.RawUtf8Length];
        Assert.True(view.TryCopyRawUtf8(data, out int written));
        Assert.Equal(data.Length, written);
        return Encoding.UTF8.GetString(data);
    }

    private static XElement ParseWritten(XmlElementView view)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true, LexicalMode = true });
        view.WriteTo(writer);
        writer.Complete();
        return XElement.Parse(Encoding.UTF8.GetString(buffer.WrittenSpan), LoadOptions.PreserveWhitespace);
    }
}
