using System.Buffers;
using System.Text.Json;
using System.Text.Xml.Json;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed class ConventionTests
{
    [Fact]
    public void Adjacent_siblings_coalesce_and_preserve_nested_attributes()
    {
        var map = new XmlJsonTranscoder(new XmlJsonTranscodeOptions { AttributePrefix = "$", TextKey = "!t" });
        const string Xml = "<r id='9'><a>x</a><a y='z'>q</a><a><b>v</b></a><c/></r>";
        const string Json = """{"r":{"$id":"9","a":["x",{"$y":"z","!t":"q"},{"b":"v"}],"c":""}}""";
        Assert.Equal(Json, Wire.ToJson(map, Xml));
        Assert.Equal(Json, Wire.ToJson(map, Wire.ToXml(map, Json)));
    }

    [Fact]
    public void Empty_element_compacts_without_dropping_empty_attributes_or_text_spaces()
    {
        var map = new XmlJsonTranscoder();
        const string Xml = "<r id=''><a></a><b> </b></r>";
        const string Json = """{"r":{"@id":"","a":"","b":" "}}""";
        Assert.Equal(Json, Wire.ToJson(map, Xml));
        var root = XElement.Parse(Wire.ToXml(map, Json), LoadOptions.PreserveWhitespace);
        Assert.Equal("", root.Attribute("id")!.Value);
        Assert.True(root.Element("a")!.IsEmpty);
        Assert.Equal(" ", root.Element("b")!.Value);
    }

    [Theory]
    [InlineData("<p>Take <content ID='dose'>two</content> tablets.</p>")]
    [InlineData("<r><a>1</a><b>2</b><a>3</a><a>4</a></r>")]
    [InlineData("<r><a>1</a> <b>2</b>  </r>")]
    [InlineData("<n:r p:key='v' xmlns:n='urn:r' xmlns:p='urn:p'>α<b xmlns='urn:b'>😃&amp;</b>é</n:r>")]
    [InlineData("<r xmlns='urn:r'><x xmlns=''><y/></x><x><y>2</y></x></r>")]
    [InlineData("<r xmlns:p='urn:p'><p:a><p:b xmlns:p='urn:other'>1</p:b><p:b>2</p:b></p:a></r>")]
    [InlineData("<r> x<a>\t</a> y<b a='&quot;&amp;&#13;'/> z</r>")]
    public void Ordered_content_survives_mixed_and_nonadjacent_runs(string xml)
    {
        var map = new XmlJsonTranscoder();
        string json = Wire.ToJson(map, xml);
        string emitted = Wire.ToXml(map, json);
        Assert.True(XNode.DeepEquals(XElement.Parse(xml, LoadOptions.PreserveWhitespace),
            XElement.Parse(emitted, LoadOptions.PreserveWhitespace)), emitted);
        Assert.Equal(json, Wire.ToJson(map, emitted));
    }

    [Theory]
    [InlineData("<p:r/>")]
    [InlineData("<r xmlns:p='urn:z' xmlns:q='urn:z' p:a='1' q:a='2'/>")]
    [InlineData("<r xmlns:xml='wrong'/>")]
    [InlineData("<r xmlns:p='http://www.w3.org/XML/1998/namespace'/>")]
    [InlineData("<r xmlns='http://www.w3.org/2000/xmlns/'/>")]
    [InlineData("<r xmlns:p=''/>")]
    public void Invalid_namespace_bindings_are_rejected(string xml) =>
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(new XmlJsonTranscoder(), xml));

    [Theory]
    [InlineData("""{"r":{"a":"1","a":"2"}}""")]
    [InlineData("""{"r":{"a":"1","@x":"2"}}""")]
    [InlineData("""{"r":{"#text":[{}]}}""")]
    [InlineData("""{"r":{"#text":[{"a":"1","b":"2"}]}}""")]
    [InlineData("""{"r":{"#text":[true]}}""")]
    [InlineData("""{"r":[]}""")]
    [InlineData("""{"r":"1","s":"2"}""")]
    [InlineData("""{}""")]
    public void Ambiguous_JSON_cannot_silently_drop_data(string json) =>
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(new XmlJsonTranscoder(), json));

    [Fact]
    public void Invalid_and_ambiguous_configuration_fails_before_input()
    {
        Assert.Throws<ArgumentException>(() => new XmlJsonTranscoder(new() { AttributePrefix = "#" }));
        Assert.Throws<ArgumentException>(() => new XmlJsonTranscoder(new() { TextKey = "child" }));
        Assert.Throws<ArgumentException>(() => new XmlJsonTranscoder(new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDepth = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(new() { MaxDocumentBytes = -1 }));
    }

    [Fact]
    public void Quotas_bound_lookahead_and_still_allow_long_repeated_runs()
    {
        var map = new XmlJsonTranscoder(new() { MaxBufferedBytes = 32 });
        string xml = "<r>" + string.Concat(Enumerable.Repeat("<a>x</a>", 5000)) + "</r>";
        Assert.Equal(xml, Wire.ToXml(map, Wire.ToJson(map, xml)));
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(map, "<r><a>" + new string('y', 40) + "</a></r>"));
        var small = new XmlJsonTranscoder(new() { MaxTokenBytes = 4 });
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(small, "<r>12345</r>"));
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(small, """{"r":"12345"}"""));
        var limited = new XmlJsonTranscoder(new() { MaxDocumentBytes = 4 });
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(limited, "<r />"));
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(limited, "<r/>"));
        var output = new ArrayBufferWriter<byte>();
        Assert.Throws<InvalidDataException>(() => map.JsonToXml(new byte[] { 123, 34, 255, 34, 58, 49, 125 }, output));
    }
}
