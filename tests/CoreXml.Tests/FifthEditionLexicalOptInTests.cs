using System.Buffers;
using System.IO;
using System.Linq;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using System.Xml;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class FifthEditionLexicalOptInTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Actual_framework_cdata_nodes_use_opt_in_split_sections(bool linq)
    {
        const string value = "a]]>b]]>c";
        var sink = new ArrayBufferWriter<byte>();
        using (var writer = new CoreUtf8XmlWriter(sink, splitCDataSections: true))
        {
            writer.WriteStartElement("r");
            WriteNode(new CoreXmlFrameworkWriter(writer), value, linq);
            writer.WriteState.ShouldBe(CoreXmlWriteState.Content);
            writer.WriteEndElement();
        }
        byte[] expected = "<r><![CDATA[a]]]]><![CDATA[>b]]]]><![CDATA[>c]]></r>"u8.ToArray();
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var native = XmlReader.Create(new MemoryStream(expected), new XmlReaderSettings { XmlResolver = null, CloseInput = true });
        native.MoveToContent(); native.ReadElementContentAsString().ShouldBe(value); native.EOF.ShouldBeTrue();
    }
    [TestCase(false,false)]
    [TestCase(false,true)]
    [TestCase(true,false)]
    [TestCase(true,true)]
    public void Actual_framework_cdata_nodes_keep_omitted_and_explicit_false_strict(bool linq, bool explicitFalse)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = explicitFalse
            ? new CoreUtf8XmlWriter(sink, splitCDataSections: false)
            : new CoreUtf8XmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => WriteNode(new CoreXmlFrameworkWriter(writer), "a]]>b", linq));
        sink.WrittenSpan.ToArray().ShouldBe(before); writer.WriteState.ShouldBe(CoreXmlWriteState.Error);
    }

    [Test]
    public void Split_option_is_appended_without_changing_existing_optional_positions()
    {
        var parameters = typeof(CoreUtf8XmlWriter).GetConstructors().ShouldHaveSingleItem().GetParameters();
        parameters.Length.ShouldBe(18);
        parameters[0].Name.ShouldBe("sink");
        parameters[7].Name.ShouldBe("documentOperations");
        parameters[16].Name.ShouldBe("predefinedEntityReferenceContent");
        parameters[17].Name.ShouldBe("splitCDataSections");
        parameters.Skip(5).ShouldAllMatch(parameter =>
        {
            parameter.ParameterType.ShouldBe(typeof(bool));
            parameter.IsOptional.ShouldBeTrue(); parameter.DefaultValue.ShouldBe(false);
        });
    }

    private static void WriteNode(XmlWriter writer, string value, bool linq)
    {
        if (linq) new XCData(value).WriteTo(writer);
        else new XmlDocument().CreateCDataSection(value).WriteTo(writer);
    }
}
