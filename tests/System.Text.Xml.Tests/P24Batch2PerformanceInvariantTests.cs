using System.Buffers;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Internal.Writer;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class P24Batch2PerformanceInvariantTests
{
    [Fact]
    public void XmlExpandedName_Get_parses_Clark_notation_empty_namespace_and_unqualified()
    {
        XmlExpandedName qualified = XmlExpandedName.Get("{urn:example:ns}Item");
        Assert.Equal("Item", qualified.Name);
        Assert.Equal("urn:example:ns", qualified.Namespace);

        XmlExpandedName emptyNs = XmlExpandedName.Get("{}Item");
        Assert.Equal("Item", emptyNs.Name);
        Assert.Equal(string.Empty, emptyNs.Namespace);

        XmlExpandedName plain = XmlExpandedName.Get("Plain");
        Assert.Equal("Plain", plain.Name);
        Assert.Equal(string.Empty, plain.Namespace);

        Assert.Throws<ArgumentException>(() => XmlExpandedName.Get("{unclosed"));
        Assert.Throws<ArgumentException>(() => XmlExpandedName.Get("{urn:ns}"));
    }

    [Fact]
    public void CoreUtf8XmlWriter_wide_namespace_scope_updates_and_inserts_bindings_cleanly()
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        using (var writer = new CoreUtf8XmlWriter(buffer, namespaceAware: true, explicitNamespaceDeclarations: true))
        {
            writer.WriteStartElement("p0", "root", "urn:ns:0");
            // Exceed the inline small-scope threshold so WideMap activates, then exercise both insert and existing-key paths.
            for (int i = 1; i <= 20; i++)
                writer.WriteAttributeString("xmlns", $"p{i}", "http://www.w3.org/2000/xmlns/", $"urn:ns:{i}");
            writer.WriteAttributeString("xmlns", "p0", "http://www.w3.org/2000/xmlns/", "urn:ns:0");
            writer.WriteElementString("p20", "Child", "urn:ns:20", "ok");
            writer.WriteEndElement();
        }

        string xml = Encoding.UTF8.GetString(buffer.WrittenSpan);
        Assert.Contains("xmlns:p0=\"urn:ns:0\"", xml, StringComparison.Ordinal);
        Assert.Contains("xmlns:p20=\"urn:ns:20\"", xml, StringComparison.Ordinal);
        Assert.Contains("<p20:Child>ok</p20:Child>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void XmlSerializer_deserializes_utf8_with_xml_declaration_attributes()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><DeclSample><Value>42</Value></DeclSample>");
        DeclSample? parsed = XmlSerializer.Deserialize<DeclSample>(bytes);
        Assert.NotNull(parsed);
        Assert.Equal(42, parsed!.Value);
    }

    public sealed class DeclSample
    {
        public int Value { get; set; }
    }
}
