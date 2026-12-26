using System.Buffers;
using System.Text.Json;
using CoreXml.Json;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.Tests;

public sealed class ConventionTests
{
    [Test]
    public void Adjacent_siblings_coalesce_and_preserve_nested_attributes()
    {
        var map = new XmlJsonTranscoder(new XmlJsonTranscodeOptions { AttributePrefix = "$", TextKey = "!t" });
        const string Xml = "<r id='9'><a>x</a><a y='z'>q</a><a><b>v</b></a><c/></r>";
        const string Json = """{"r":{"$id":"9","a":["x",{"$y":"z","!t":"q"},{"b":"v"}],"c":""}}""";
        Wire.ToJson(map, Xml).ShouldBe(Json);
        Wire.ToJson(map, Wire.ToXml(map, Json)).ShouldBe(Json);
    }

    [Test]
    public void Empty_element_compacts_without_dropping_empty_attributes_or_text_spaces()
    {
        var map = new XmlJsonTranscoder();
        const string Xml = "<r id=''><a></a><b> </b></r>";
        const string Json = """{"r":{"@id":"","a":"","b":" "}}""";
        Wire.ToJson(map, Xml).ShouldBe(Json);
        var root = XElement.Parse(Wire.ToXml(map, Json), LoadOptions.PreserveWhitespace);
        root.Attribute("id")!.Value.ShouldBe("");
        root.Element("a")!.IsEmpty.ShouldBeTrue();
        root.Element("b")!.Value.ShouldBe(" ");
    }
    [TestCase("<p>Take <content ID='dose'>two</content> tablets.</p>")]
    [TestCase("<r><a>1</a><b>2</b><a>3</a><a>4</a></r>")]
    [TestCase("<r><a>1</a> <b>2</b>  </r>")]
    [TestCase("<n:r p:key='v' xmlns:n='urn:r' xmlns:p='urn:p'>α<b xmlns='urn:b'>😃&amp;</b>é</n:r>")]
    [TestCase("<r xmlns='urn:r'><x xmlns=''><y/></x><x><y>2</y></x></r>")]
    [TestCase("<r xmlns:p='urn:p'><p:a><p:b xmlns:p='urn:other'>1</p:b><p:b>2</p:b></p:a></r>")]
    [TestCase("<r> x<a>\t</a> y<b a='&quot;&amp;&#13;'/> z</r>")]
    public void Ordered_content_survives_mixed_and_nonadjacent_runs(string xml)
    {
        var map = new XmlJsonTranscoder();
        string json = Wire.ToJson(map, xml);
        string emitted = Wire.ToXml(map, json);
        XNode.DeepEquals(XElement.Parse(xml, LoadOptions.PreserveWhitespace),
            XElement.Parse(emitted, LoadOptions.PreserveWhitespace)).ShouldBeTrue(emitted);
        Wire.ToJson(map, emitted).ShouldBe(json);
    }
    [TestCase("<p:r/>")]
    [TestCase("<r xmlns:p='urn:z' xmlns:q='urn:z' p:a='1' q:a='2'/>")]
    [TestCase("<r xmlns:xml='wrong'/>")]
    [TestCase("<r xmlns:p='http://www.w3.org/XML/1998/namespace'/>")]
    [TestCase("<r xmlns='http://www.w3.org/2000/xmlns/'/>")]
    [TestCase("<r xmlns:p=''/>")]
    public void Invalid_namespace_bindings_are_rejected(string xml) =>
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(new XmlJsonTranscoder(), xml));
    [TestCase("""{"r":{"a":"1","a":"2"}}""")]
    [TestCase("""{"r":{"a":"1","@x":"2"}}""")]
    [TestCase("""{"r":{"#text":[{}]}}""")]
    [TestCase("""{"r":{"#text":[{"a":"1","b":"2"}]}}""")]
    [TestCase("""{"r":{"#text":[true]}}""")]
    [TestCase("""{"r":[]}""")]
    [TestCase("""{"r":"1","s":"2"}""")]
    [TestCase("""{}""")]
    public void Ambiguous_JSON_cannot_silently_drop_data(string json) =>
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(new XmlJsonTranscoder(), json));

    [Test]
    public void Invalid_and_ambiguous_configuration_fails_before_input()
    {
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "#" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = "child" }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => new XmlJsonTranscoder(new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDepth = 0 }));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDocumentBytes = -1 }));
    }

    [Test]
    public void Quotas_bound_lookahead_and_still_allow_long_repeated_runs()
    {
        var map = new XmlJsonTranscoder(new() { MaxBufferedBytes = 32 });
        string xml = "<r>" + string.Concat(Enumerable.Repeat("<a>x</a>", 5000)) + "</r>";
        Wire.ToXml(map, Wire.ToJson(map, xml)).ShouldBe(xml);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(map, "<r><a>" + new string('y', 40) + "</a></r>"));
        var small = new XmlJsonTranscoder(new() { MaxTokenBytes = 4 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(small, "<r>12345</r>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(small, """{"r":"12345"}"""));
        var limited = new XmlJsonTranscoder(new() { MaxDocumentBytes = 4 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(limited, "<r />"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(limited, "<r/>"));
        var output = new ArrayBufferWriter<byte>();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => map.JsonToXml(new byte[] { 123, 34, 255, 34, 58, 49, 125 }, output));
    }
}
