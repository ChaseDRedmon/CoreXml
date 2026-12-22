using System.Xml;
using System.Xml.Serialization;
using P4Performance;
using Xunit;

namespace CoreXml.Tests;

public sealed class BclDocumentTests
{
    public sealed class Payload
    {
        public int Value { get; set; }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  <!--end--><?done ok?>")]
    public void Serializer_and_completeness_check_reach_eof_on_one_document(string suffix)
    {
        using var text = new StringReader("<Payload><Value>42</Value></Payload>" + suffix);
        using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var value = Assert.IsType<Payload>(new System.Xml.Serialization.XmlSerializer(typeof(Payload)).Deserialize(reader));
        Assert.Equal(42, value.Value);
        Assert.True(BclDocument.IsComplete(reader));
        Assert.True(reader.EOF);
    }

    [Theory]
    [InlineData("<a></a>", true)]
    [InlineData("<a></a> <!--ok--> ", true)]
    [InlineData("<a></a> <!--ok--> <second/>", false)]
    [InlineData("<a></a>trailing", false)]
    [InlineData("<outer><a></a></outer>", false)]
    public void Only_an_outstanding_root_end_tag_can_be_consumed(string xml, bool complete)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment });
        while (reader.Read() && reader.NodeType != XmlNodeType.EndElement)
        {
        }

        Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
        Assert.Equal(complete, BclDocument.IsComplete(reader));
        Assert.Equal(complete, reader.EOF);
    }

    [Fact]
    public void Additional_document_content_is_still_rejected()
    {
        using var text = new StringReader("<a></a><second/>");
        using var reader = XmlReader.Create(text, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Document });
        reader.ReadStartElement("a");
        Assert.Equal(XmlNodeType.EndElement, reader.NodeType);
        Assert.Throws<XmlException>(() => BclDocument.IsComplete(reader));
    }
}
