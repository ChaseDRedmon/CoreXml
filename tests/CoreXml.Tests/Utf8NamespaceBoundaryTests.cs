using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using W = CoreXml.Utf8XmlWriter;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8NamespaceBoundaryTests
{
    private const string Xml = "http://www.w3.org/XML/1998/namespace";
    private const string Xmlns = "http://www.w3.org/2000/xmlns/";
    private static PullToken T(PullTokenKind kind, string name, string value = "", string uri = "") =>
        new(kind, name, value, uri);

    [Test]
    public void Invalid_child_tag_never_commits_its_bytes()
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Text("");
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r>");
        w.StartElement("p:c"); w.Attribute("xmlns:p", "u"); w.Attribute("xmlns:q", "u");
        w.Attribute("p:a", "1"); w.Attribute("q:a", "2");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => w.EndElement());
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r>");
        w.BytesWritten.ShouldBe(3L);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Complete());
    }

    [Test]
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
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(xml);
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
        NUnit.Framework.Assert.That(elements, Is.EqualTo(new[] { "r|d", "c|", "p:x|v", "p:y|u", "z|d" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
    }

    [Test]
    public void Writer_declaration_count_and_byte_quotas_have_exact_edges()
    {
        const string wire = "<p:r xmlns:p=\"u\" p:a=\"&amp;\"/>";
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 2, Encoding.UTF8.GetByteCount(wire), namespaceMode: true);
        w.StartElement("p:r"); w.Attribute("xmlns:p", "u"); w.Attribute("p:a", "&"); w.EndElement(); w.Complete();
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(wire);
        EverySplit(wire, new[] { T(PullTokenKind.StartElement, "p:r", uri: "u"),
            T(PullTokenKind.NamespaceDeclaration, "xmlns:p", "u", Xmlns), T(PullTokenKind.Attribute, "p:a", "&", "u"),
            T(PullTokenKind.EndElement, "p:r", uri: "u") });
        using var native = XmlReader.Create(new StringReader(wire));
        native.Read().ShouldBeTrue(); native.NamespaceURI.ShouldBe("u"); native.GetAttribute("a", "u").ShouldBe("&");
        sink = new(); w = new W(sink, 8, 64, 2, Encoding.UTF8.GetByteCount(wire) - 1, namespaceMode: true);
        w.StartElement("p:r"); w.Attribute("xmlns:p", "u");
        ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => w.Attribute("p:a", "&")); sink.WrittenSpan.ToArray().ShouldBeEmpty();
    }
    [TestCase("xmlns:p","")]
    [TestCase("xmlns:xml","wrong")]
    [TestCase("xmlns:xmlns","u")]
    [TestCase("xmlns",Xml)]
    [TestCase("xmlns:p",Xml)]
    [TestCase("xmlns",Xmlns)]
    [TestCase("xmlns:p",Xmlns)]
    public void Writer_reserved_bindings_fail_before_current_tag_bytes(string name, string value)
    {
        var sink = new ArrayBufferWriter<byte>();
        var w = new W(sink, 8, 64, 8, 4096, namespaceMode: true);
        w.StartElement("r"); w.Attribute(name, value);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => w.EndElement());
        sink.WrittenSpan.ToArray().ShouldBeEmpty(); w.BytesWritten.ShouldBe(0L);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w.Complete());
    }

    private static void EverySplit(string xml, PullToken[] expected)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        for (int split = 0; split <= bytes.Length; split++)
            PullTokenTestHelper.ReadSplit(bytes, split).ShouldBe(expected);
    }
}
