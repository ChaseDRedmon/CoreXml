using System.Xml;
using System.Xml.Serialization;
using P4Performance;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class BclDocumentTests
{
    public sealed class Payload
    {
        public int Value { get; set; }
    }
    [TestCase("")]
    [TestCase("  <!--end--><?done ok?>")]
    public void Serializer_and_completeness_check_reach_eof_on_one_document(string suffix)
    {
        using var text = new StringReader("<Payload><Value>42</Value></Payload>" + suffix);
        using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var value = new System.Xml.Serialization.XmlSerializer(typeof(Payload)).Deserialize(reader).ShouldBeOfType<Payload>();
        value.Value.ShouldBe(42);
        BclDocument.IsComplete(reader).ShouldBeTrue();
        reader.EOF.ShouldBeTrue();
    }
    [TestCase("<a></a>",true)]
    [TestCase("<a></a> <!--ok--> ",true)]
    [TestCase("<a></a> <!--ok--> <second/>",false)]
    [TestCase("<a></a>trailing",false)]
    [TestCase("<outer><a></a></outer>",false)]
    public void Only_an_outstanding_root_end_tag_can_be_consumed(string xml, bool complete)
    {
        using var text = new StringReader(xml);
        using var reader = XmlReader.Create(text, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Fragment });
        while (reader.Read() && reader.NodeType != XmlNodeType.EndElement)
        {
        }

        reader.NodeType.ShouldBe(XmlNodeType.EndElement);
        BclDocument.IsComplete(reader).ShouldBe(complete);
        reader.EOF.ShouldBe(complete);
    }

    [Test]
    public void Additional_document_content_is_still_rejected()
    {
        using var text = new StringReader("<a></a><second/>");
        using var reader = XmlReader.Create(text, new XmlReaderSettings { ConformanceLevel = ConformanceLevel.Document });
        reader.ReadStartElement("a");
        reader.NodeType.ShouldBe(XmlNodeType.EndElement);
        ShouldlyTestExtensions.ShouldThrowExact<XmlException>(() => BclDocument.IsComplete(reader));
    }
}
