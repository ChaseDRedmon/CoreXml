using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P24Batch2PerformanceInvariantTests
{
    [Test]
    public void XmlExpandedName_Get_parses_Clark_notation_empty_namespace_and_unqualified()
    {
        XmlExpandedName qualified = XmlExpandedName.Get("{urn:example:ns}Item");
        qualified.Name.ShouldBe("Item");
        qualified.Namespace.ShouldBe("urn:example:ns");

        XmlExpandedName emptyNs = XmlExpandedName.Get("{}Item");
        emptyNs.Name.ShouldBe("Item");
        emptyNs.Namespace.ShouldBe(string.Empty);

        XmlExpandedName plain = XmlExpandedName.Get("Plain");
        plain.Name.ShouldBe("Plain");
        plain.Namespace.ShouldBe(string.Empty);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlExpandedName.Get("{unclosed"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => XmlExpandedName.Get("{urn:ns}"));
    }

    [Test]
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
        xml.ShouldContain("xmlns:p0=\"urn:ns:0\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("xmlns:p20=\"urn:ns:20\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("<p20:Child>ok</p20:Child>",Shouldly.Case.Sensitive);
    }

    [Test]
    public void XmlSerializer_deserializes_utf8_with_xml_declaration_attributes()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><DeclSample><Value>42</Value></DeclSample>");
        DeclSample? parsed = XmlSerializer.Deserialize<DeclSample>(bytes);
        parsed.ShouldNotBeNull();
        parsed!.Value.ShouldBe(42);
    }

    public sealed class DeclSample
    {
        public int Value { get; set; }
    }
}
