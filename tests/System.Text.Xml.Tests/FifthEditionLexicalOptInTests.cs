using System.Buffers;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Writer;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class FifthEditionLexicalOptInTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Actual_framework_cdata_nodes_use_opt_in_split_sections(bool linq)
    {
        const string value = "a]]>b]]>c";
        var sink = new ArrayBufferWriter<byte>();
        using (var writer = new FifthEditionXmlWriter(sink, splitCDataSections: true))
        {
            writer.WriteStartElement("r");
            WriteNode(new CoreXmlFrameworkWriter(writer), value, linq);
            Assert.Equal(CoreXmlWriteState.Content, writer.WriteState);
            writer.WriteEndElement();
        }
        byte[] expected = "<r><![CDATA[a]]]]><![CDATA[>b]]]]><![CDATA[>c]]></r>"u8.ToArray();
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        using var native = XmlReader.Create(new MemoryStream(expected), new XmlReaderSettings { XmlResolver = null, CloseInput = true });
        native.MoveToContent(); Assert.Equal(value, native.ReadElementContentAsString()); Assert.True(native.EOF);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Actual_framework_cdata_nodes_keep_omitted_and_explicit_false_strict(bool linq, bool explicitFalse)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = explicitFalse
            ? new FifthEditionXmlWriter(sink, splitCDataSections: false)
            : new FifthEditionXmlWriter(sink);
        writer.WriteStartElement("r");
        byte[] before = sink.WrittenSpan.ToArray();
        Assert.Throws<ArgumentException>(() => WriteNode(new CoreXmlFrameworkWriter(writer), "a]]>b", linq));
        Assert.Equal(before, sink.WrittenSpan.ToArray()); Assert.Equal(CoreXmlWriteState.Error, writer.WriteState);
    }

    [Fact]
    public void Split_option_is_appended_without_changing_existing_optional_positions()
    {
        var parameters = Assert.Single(typeof(FifthEditionXmlWriter).GetConstructors()).GetParameters();
        Assert.Equal(18, parameters.Length);
        Assert.Equal("sink", parameters[0].Name);
        Assert.Equal("documentOperations", parameters[7].Name);
        Assert.Equal("predefinedEntityReferenceContent", parameters[16].Name);
        Assert.Equal("splitCDataSections", parameters[17].Name);
        Assert.All(parameters.Skip(5), parameter =>
        {
            Assert.Equal(typeof(bool), parameter.ParameterType);
            Assert.True(parameter.IsOptional); Assert.Equal(false, parameter.DefaultValue);
        });
    }

    private static void WriteNode(XmlWriter writer, string value, bool linq)
    {
        if (linq) new XCData(value).WriteTo(writer);
        else new XmlDocument().CreateCDataSection(value).WriteTo(writer);
    }
}
