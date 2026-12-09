using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using Xunit;
using R = System.Text.Xml.Utf8XmlReader;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

public sealed class Utf8NamespaceBoundaryTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private static R.Token T(R.TokenKind kind, string name, string value = "", string uri = "") =>
        new(kind, name, value) { NamespaceUri = uri };

    [Fact]
    public void Whole_tag_resolution_default_undeclaration_and_scope_pop_have_literal_events()
    {
        const string xml = "<p:r p:a='1' a='2' xmlns='d' xmlns:p='u'><c xmlns='' xmlns:p='v' p:a='3' xml:lang='en'/><p:c/><c/></p:r>";
        var expected = new[] {
            T(R.TokenKind.StartElement,"p:r",uri:"u"), T(R.TokenKind.Attribute,"p:a","1","u"),
            T(R.TokenKind.Attribute,"a","2"), T(R.TokenKind.NamespaceDeclaration,"xmlns","d",Xmlns),
            T(R.TokenKind.NamespaceDeclaration,"xmlns:p","u",Xmlns), T(R.TokenKind.StartElement,"c"),
            T(R.TokenKind.NamespaceDeclaration,"xmlns","",Xmlns), T(R.TokenKind.NamespaceDeclaration,"xmlns:p","v",Xmlns),
            T(R.TokenKind.Attribute,"p:a","3","v"), T(R.TokenKind.Attribute,"xml:lang","en",Xml),
            T(R.TokenKind.EndElement,"c"), T(R.TokenKind.StartElement,"p:c",uri:"u"), T(R.TokenKind.EndElement,"p:c",uri:"u"),
            T(R.TokenKind.StartElement,"c",uri:"d"), T(R.TokenKind.EndElement,"c",uri:"d"), T(R.TokenKind.EndElement,"p:r",uri:"u") };
        EverySplit(xml, expected);
        using var native = XmlReader.Create(new StringReader(xml));
        var elements = new List<string>();
        var attrs = new List<string>();
        while (native.Read())
        {
            if (native.NodeType != XmlNodeType.Element) continue;
            elements.Add(native.Name + "|" + native.NamespaceURI);
            while (native.MoveToNextAttribute()) attrs.Add(native.Name + "|" + native.NamespaceURI + "|" + native.Value);
            native.MoveToElement();
        }
        Assert.Equal(new[] { "p:r|u", "c|", "p:c|u", "c|d" }, elements, StringComparer.Ordinal);
        Assert.Equal(new[] { "p:a|u|1", "a||2", "xmlns|"+Xmlns+"|d", "xmlns:p|"+Xmlns+"|u", "xmlns|"+Xmlns+"|", "xmlns:p|"+Xmlns+"|v", "p:a|v|3", "xml:lang|"+Xml+"|en" }, attrs, StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("<r xmlns:p=''/>")]
    [InlineData("<r xmlns:xml='wrong'/>")]
    [InlineData("<r xmlns:xmlns='u'/>")]
    [InlineData("<r xmlns='http://www.w3.org/XML/1998/namespace'/>")]
    [InlineData("<r xmlns:p='http://www.w3.org/XML/1998/namespace'/>")]
    [InlineData("<r xmlns='http://www.w3.org/2000/xmlns/'/>")]
    [InlineData("<r xmlns:p='http://www.w3.org/2000/xmlns/'/>")]
    [InlineData("<xmlns:r/>", false)] // Namespaces §3 forbids this even though System.Xml accepts it.
    [InlineData("<p:r/>")]
    [InlineData("<r p:a='1'/>")]
    [InlineData("<r xmlns:p='u' xmlns:q='u' p:a='1' q:a='2'/>")]
    [InlineData("<r a='1' a='2'/>")]
    [InlineData("<r xmlns:p='u' xmlns:p='v'/>")]
    [InlineData("<p:r xmlns:p='u' xmlns:q='u'></q:r>")]
    [InlineData("<a:b:c/>")]
    [InlineData("<:r/>")]
    [InlineData("<r:/>")]
    public void Invalid_namespace_documents_fail_at_every_split(string xml, bool nativeRejects = true)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(namespaceAware: true);
            Assert.ThrowsAny<FormatException>(() => { r.Feed(bytes.AsSpan(0, split), false, out _); r.Feed(bytes.AsSpan(split), true, out _); });
            Assert.Throws<InvalidOperationException>(() => r.Feed(ReadOnlySpan<byte>.Empty, true, out _));
        }
        using var native = XmlReader.Create(new StringReader(xml));
        if (nativeRejects) Assert.Throws<XmlException>(() => { while (native.Read()) { } });
        else while (native.Read()) { }
    }

    [Fact]
    public void Same_local_attributes_in_distinct_namespaces_are_not_duplicates()
    {
        EverySplit("<r xmlns:p='u' xmlns:q='v' p:a='1' q:a='2' a='3'/>", new[] {
            T(R.TokenKind.StartElement,"r"), T(R.TokenKind.NamespaceDeclaration,"xmlns:p","u",Xmlns),
            T(R.TokenKind.NamespaceDeclaration,"xmlns:q","v",Xmlns), T(R.TokenKind.Attribute,"p:a","1","u"),
            T(R.TokenKind.Attribute,"q:a","2","v"), T(R.TokenKind.Attribute,"a","3"), T(R.TokenKind.EndElement,"r") });
    }

    [Fact]
    public void Invalid_child_tag_never_commits_its_bytes_or_partial_reader_events()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Text("");
        Assert.Equal("<r>", Encoding.UTF8.GetString(sink.WrittenSpan));
        w.StartElement("p:c"); w.Attribute("xmlns:p", "u"); w.Attribute("xmlns:q", "u");
        w.Attribute("p:a", "1"); w.Attribute("q:a", "2");
        Assert.Throws<FormatException>(() => w.EndElement());
        Assert.Equal("<r>", Encoding.UTF8.GetString(sink.WrittenSpan));
        Assert.Equal(3L, w.BytesWritten);
        Assert.Throws<InvalidOperationException>(() => w.Complete());
        var invalid = new R(namespaceAware: true);
        Assert.Equal(new[] { T(R.TokenKind.StartElement,"r") }, invalid.Feed("<r>"u8, false, out _));
        const string pending = "<c xmlns:p='u' xmlns:q='u' p:a='1' q:a='2'";
        foreach (byte b in Encoding.UTF8.GetBytes(pending))
        {
            Assert.Empty(invalid.Feed(new byte[] { b }, false, out int consumed));
            Assert.Equal(1, consumed);
        }
        Assert.Throws<FormatException>(() => invalid.Feed("/>"u8, false, out _));
        Assert.Throws<InvalidOperationException>(() => invalid.Feed("</r>"u8, true, out _));
        var r = new R(namespaceAware: true);
        Assert.Empty(r.Feed("<p:r p:a='1' xmlns:p='u'"u8, false, out _));
        Assert.Equal(new[] { T(R.TokenKind.StartElement,"p:r",uri:"u"), T(R.TokenKind.Attribute,"p:a","1","u"), T(R.TokenKind.NamespaceDeclaration,"xmlns:p","u",Xmlns), T(R.TokenKind.EndElement,"p:r",uri:"u") }, r.Feed("/>"u8, true, out _));
    }

    [Fact]
    public void Writer_nested_default_reset_and_prefix_rebinding_restore_parent_scope()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Attribute("xmlns", "d"); w.Attribute("xmlns:p", "u");
        w.StartElement("c"); w.Attribute("xmlns", ""); w.Attribute("xmlns:p", "v");
        w.StartElement("p:x"); w.EndElement(); w.EndElement();
        w.StartElement("p:y"); w.EndElement(); w.StartElement("z"); w.EndElement();
        w.EndElement(); w.Complete();
        const string xml = "<r xmlns=\"d\" xmlns:p=\"u\"><c xmlns=\"\" xmlns:p=\"v\"><p:x/></c><p:y/><z/></r>";
        Assert.Equal(xml, Encoding.UTF8.GetString(sink.WrittenSpan));
        EverySplit(xml, new[] {
            T(R.TokenKind.StartElement,"r",uri:"d"), T(R.TokenKind.NamespaceDeclaration,"xmlns","d",Xmlns),
            T(R.TokenKind.NamespaceDeclaration,"xmlns:p","u",Xmlns), T(R.TokenKind.StartElement,"c"),
            T(R.TokenKind.NamespaceDeclaration,"xmlns","",Xmlns), T(R.TokenKind.NamespaceDeclaration,"xmlns:p","v",Xmlns),
            T(R.TokenKind.StartElement,"p:x",uri:"v"), T(R.TokenKind.EndElement,"p:x",uri:"v"), T(R.TokenKind.EndElement,"c"),
            T(R.TokenKind.StartElement,"p:y",uri:"u"), T(R.TokenKind.EndElement,"p:y",uri:"u"),
            T(R.TokenKind.StartElement,"z",uri:"d"), T(R.TokenKind.EndElement,"z",uri:"d"), T(R.TokenKind.EndElement,"r",uri:"d") });
        using var native = XmlReader.Create(new StringReader(xml));
        var elements = new List<string>();
        while (native.Read())
            if (native.NodeType == XmlNodeType.Element) elements.Add(native.Name + "|" + native.NamespaceURI);
        Assert.Equal(new[] { "r|d", "c|", "p:x|v", "p:y|u", "z|d" }, elements, StringComparer.Ordinal);
    }

    [Fact]
    public void Declaration_count_and_expanded_output_quotas_have_exact_edges()
    {
        const string xml = "<r xmlns='u'/>";
        // r+u, xmlns+u+xmlns-URI, r+u = 39 UTF-16 units.
        int output = 2 + 5 + 1 + Xmlns.Length + 2;
        Assert.Equal(39, output);
        Assert.Equal(3, new R(new(MaxAttributes: 1, MaxOutputCharacters: output), true).Feed(Encoding.UTF8.GetBytes(xml), true, out _).Length);
        Assert.Equal(R.FailureKind.ResourceLimit, Assert.Throws<R.PolicyException>(() => new R(new(MaxOutputCharacters: output - 1), true).Feed(Encoding.UTF8.GetBytes(xml), true, out _)).Kind);
        Assert.Throws<R.PolicyException>(() => new R(new(MaxAttributes: 1), true).Feed("<r xmlns='u' a='1'/>"u8, true, out _));
        const string wire = "<p:r xmlns:p=\"u\" p:a=\"&amp;\"/>";
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 2, Encoding.UTF8.GetByteCount(wire), namespaceMode: true);
        w.StartElement("p:r"); w.Attribute("xmlns:p", "u"); w.Attribute("p:a", "&"); w.EndElement(); w.Complete();
        Assert.Equal(wire, Encoding.UTF8.GetString(sink.WrittenSpan));
        EverySplit(wire, new[] { T(R.TokenKind.StartElement,"p:r",uri:"u"),
            T(R.TokenKind.NamespaceDeclaration,"xmlns:p","u",Xmlns), T(R.TokenKind.Attribute,"p:a","&","u"),
            T(R.TokenKind.EndElement,"p:r",uri:"u") });
        using var native = XmlReader.Create(new StringReader(wire));
        Assert.True(native.Read()); Assert.Equal("u", native.NamespaceURI); Assert.Equal("&", native.GetAttribute("a", "u"));
        sink = new(); w = new W(sink, 8, 64, 2, Encoding.UTF8.GetByteCount(wire) - 1, namespaceMode: true);
        w.StartElement("p:r"); w.Attribute("xmlns:p", "u");
        Assert.Throws<InvalidOperationException>(() => w.Attribute("p:a", "&")); Assert.Empty(sink.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData("xmlns:p", "")]
    [InlineData("xmlns:xml", "wrong")]
    [InlineData("xmlns:xmlns", "u")]
    [InlineData("xmlns", Xml)]
    [InlineData("xmlns:p", Xml)]
    [InlineData("xmlns", Xmlns)]
    [InlineData("xmlns:p", Xmlns)]
    public void Writer_reserved_bindings_fail_before_current_tag_bytes(string name, string value)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Attribute(name, value);
        Assert.Throws<FormatException>(() => w.EndElement());
        Assert.Empty(sink.WrittenSpan.ToArray()); Assert.Equal(0L, w.BytesWritten);
        Assert.Throws<InvalidOperationException>(() => w.Complete());
    }

    [Fact]
    public void Explicit_correct_xml_binding_and_implicit_xml_prefix_are_legal()
    {
        EverySplit("<xml:r xml:lang='en' xmlns:xml='http://www.w3.org/XML/1998/namespace'/>", new[] {
            T(R.TokenKind.StartElement,"xml:r",uri:Xml), T(R.TokenKind.Attribute,"xml:lang","en",Xml),
            T(R.TokenKind.NamespaceDeclaration,"xmlns:xml",Xml,Xmlns), T(R.TokenKind.EndElement,"xml:r",uri:Xml) });
    }

    private static void EverySplit(string xml, R.Token[] expected)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
        {
            var r = new R(namespaceAware: true);
            var actual = new List<R.Token>(r.Feed(bytes.AsSpan(0, split), false, out int consumed));
            Assert.Equal(split, consumed);
            actual.AddRange(r.Feed(bytes.AsSpan(split), true, out consumed));
            Assert.Equal(bytes.Length - split, consumed); Assert.Equal(expected, actual.ToArray());
        }
    }
}
