using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using Xunit;
using W = System.Text.Xml.Utf8XmlWriter;

namespace SystemTextXml.Tests;

public sealed class Utf8NamespaceBoundaryTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private static PullToken T(PullTokenKind kind, string name, string value = "", string uri = "") =>
        new(kind, name, value, uri);

    [Fact]
    public void Invalid_child_tag_never_commits_its_bytes()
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
            T(PullTokenKind.StartElement, "r", uri: "d"), T(PullTokenKind.NamespaceDeclaration, "xmlns", "d", Xmlns),
            T(PullTokenKind.NamespaceDeclaration, "xmlns:p", "u", Xmlns), T(PullTokenKind.StartElement, "c"),
            T(PullTokenKind.NamespaceDeclaration, "xmlns", "", Xmlns), T(PullTokenKind.NamespaceDeclaration, "xmlns:p", "v", Xmlns),
            T(PullTokenKind.StartElement, "p:x", uri: "v"), T(PullTokenKind.EndElement, "p:x", uri: "v"), T(PullTokenKind.EndElement, "c"),
            T(PullTokenKind.StartElement, "p:y", uri: "u"), T(PullTokenKind.EndElement, "p:y", uri: "u"),
            T(PullTokenKind.StartElement, "z", uri: "d"), T(PullTokenKind.EndElement, "z", uri: "d"), T(PullTokenKind.EndElement, "r", uri: "d") });
        using var native = XmlReader.Create(new StringReader(xml));
        var elements = new List<string>();
        while (native.Read())
            if (native.NodeType == XmlNodeType.Element) elements.Add(native.Name + "|" + native.NamespaceURI);
        Assert.Equal(new[] { "r|d", "c|", "p:x|v", "p:y|u", "z|d" }, elements, StringComparer.Ordinal);
    }

    [Fact]
    public void Writer_declaration_count_and_byte_quotas_have_exact_edges()
    {
        const string wire = "<p:r xmlns:p=\"u\" p:a=\"&amp;\"/>";
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 2, Encoding.UTF8.GetByteCount(wire), namespaceMode: true);
        w.StartElement("p:r"); w.Attribute("xmlns:p", "u"); w.Attribute("p:a", "&"); w.EndElement(); w.Complete();
        Assert.Equal(wire, Encoding.UTF8.GetString(sink.WrittenSpan));
        EverySplit(wire, new[] { T(PullTokenKind.StartElement, "p:r", uri: "u"),
            T(PullTokenKind.NamespaceDeclaration, "xmlns:p", "u", Xmlns), T(PullTokenKind.Attribute, "p:a", "&", "u"),
            T(PullTokenKind.EndElement, "p:r", uri: "u") });
        using var native = XmlReader.Create(new StringReader(wire));
        Assert.True(native.Read()); Assert.Equal("u", native.NamespaceURI); Assert.Equal("&", native.GetAttribute("a", "u"));
        sink = new(); w = new W(sink, 8, 64, 2, Encoding.UTF8.GetByteCount(wire) - 1, namespaceMode: true);
        w.StartElement("p:r"); w.Attribute("xmlns:p", "u");
        Assert.Throws<System.Text.Xml.XmlProcessingException>(() => w.Attribute("p:a", "&")); Assert.Empty(sink.WrittenSpan.ToArray());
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

    private static void EverySplit(string xml, PullToken[] expected)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
            Assert.Equal(expected, PullTokenTestHelper.ReadSplit(bytes, split));
    }
}
