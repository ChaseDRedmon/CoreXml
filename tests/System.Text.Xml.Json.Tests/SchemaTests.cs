using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Json;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed class SchemaTests
{
    internal const string Input = """
        <r:Order a:Id="9223372036854775807" xmlns:r="urn:order" xmlns:a="urn:attrs">
          <Amount>+0012.450</Amount><Tax>-1.25E+2</Tax><Paid>1</Paid><Data>AQID</Data>
          <Note xmlns:i="http://www.w3.org/2001/XMLSchema-instance" i:nil="true"/>
          <Lines><z:L xmlns:z="urn:line" lang="fr">hé<![CDATA[llo]]> &amp; 😀</z:L></Lines>
          <Tag>7</Tag><Names><Item>a</Item></Names>
        </r:Order>
        """;

    [Theory]
    [InlineData("reflection")]
    [InlineData("context")]
    [InlineData("metadata")]
    public void Contract_round_trip_uses_expanded_names_and_preserves_primitive_types(string path)
    {
        var options = new XmlJsonTranscodeOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        XmlJsonTranscoder map = path switch
        {
            "context" => XmlJsonTranscoder.FromContext<Order>(WireContext.Default, options),
            "reflection" => XmlJsonTranscoder.FromOptions<Order>(new XmlSerializerOptions(), options),
            _ => XmlJsonTranscoder.FromMetadata(WireContext.Default.GetTypeInfo(typeof(Order))!, WireContext.Default, options),
        };
        string json = Wire.ToJson(map, Input);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement order = document.RootElement.GetProperty("order");
        Assert.Equal(long.MaxValue, order.GetProperty("@id").GetInt64());
        Assert.True(order.GetProperty("paid").GetBoolean());
        Assert.Equal(-125, order.GetProperty("tax").GetDouble());
        Assert.Equal(12.450m, order.GetProperty("amount").GetDecimal());
        Assert.Equal(new byte[] { 1, 2, 3 }, order.GetProperty("data").GetBytesFromBase64());
        Assert.Equal(JsonValueKind.Null, order.GetProperty("note").ValueKind);
        Assert.Equal(7, Assert.Single(order.GetProperty("tag").EnumerateArray()).GetInt32());
        Assert.Equal("a", Assert.Single(order.GetProperty("names").EnumerateArray()).GetString());
        JsonElement line = Assert.Single(order.GetProperty("lines").EnumerateArray());
        Assert.Equal("fr", line.GetProperty("@lang").GetString());
        Assert.Equal("héllo & 😀", line.GetProperty("#text").GetString());

        string xml = Wire.ToXml(map, json);
        XElement emitted = XElement.Parse(xml);
        Assert.Equal(XName.Get("Order", "urn:order"), emitted.Name);
        Assert.Equal(long.MaxValue, (long)emitted.Attribute(XName.Get("Id", "urn:attrs"))!);
        Assert.Equal("héllo & 😀", emitted.Element("Lines")!.Element(XName.Get("L", "urn:line"))!.Value);
        Assert.Equal("true", emitted.Element("Note")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value);
        Assert.Equal(json, Wire.ToJson(map, xml));
        Order parsed = XmlSerializer.Deserialize<Order>(xml, WireContext.Default)!;
        Assert.Equal(new[] { 7 }, parsed.Tags);
        Assert.Equal(new[] { "a" }, parsed.Names);
        Assert.Null(parsed.Note);
    }

    [Fact]
    public void Model_constructors_and_accessors_are_never_dispatched()
    {
        var map = XmlJsonTranscoder.FromContext<Forbidden>(WireContext.Default);
        const string Xml = "<Forbidden><Count>5</Count></Forbidden>";
        const string Json = """{"Forbidden":{"Count":5}}""";
        Assert.Equal(Json, Wire.ToJson(map, Xml));
        Assert.Equal(Xml, Wire.ToXml(map, Json));
        var contract = new XmlTypeInfo<Forbidden>("X", () => throw new InvalidOperationException(),
            [new XmlPropertyInfo("N", typeof(int), _ => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException(), isRequired: true)]);
        var explicitMap = XmlJsonTranscoder.FromMetadata(contract);
        Assert.Equal("""{"X":{"N":1}}""", Wire.ToJson(explicitMap, "<X><N>1</N></X>"));
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(explicitMap, "<X/>"));
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(explicitMap, """{"X":{}}"""));
    }

    [Fact]
    public void Adjacent_unwrapped_items_and_empty_wrappers_are_distinct()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        const string Json = """{"Order":{"Lines":[],"Tag":[1,2,3]}}""";
        string xml = Wire.ToXml(map, Json);
        Assert.Equal(Json, Wire.ToJson(map, xml));
        Assert.Equal(3, XElement.Parse(xml).Elements("Tag").Count());
    }

    [Theory]
    [InlineData("<Tag>2147483648</Tag>")]
    [InlineData("<Tag>1junk</Tag>")]
    [InlineData("<Tag>1</Tag><Names/><Tag>2</Tag>")]
    [InlineData("<Tag>5</Tag><Paid>True</Paid>")]
    [InlineData("<Paid>1</Paid><Paid>0</Paid>")]
    [InlineData("<Paid xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'/>")]
    [InlineData("<Note xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'>s</Note>")]
    [InlineData("<Amount>1.2no</Amount>")]
    [InlineData("<Tax>Infinity</Tax>")]
    [InlineData("<Tax>NaN</Tax>")]
    [InlineData("<Lines><L>bad namespace</L></Lines>")]
    [InlineData("<Data>a!b</Data>")]
    [InlineData("<Unknown/>")]
    public void Wrong_XML_shape_is_rejected(string content)
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(map, "<r:Order xmlns:r='urn:order'>" + content + "</r:Order>"));
    }

    [Theory]
    [InlineData("""{"Tag":1}""")]
    [InlineData("""{"Tag":[null]}""")]
    [InlineData("""{"Tag":[2147483648]}""")]
    [InlineData("""{"Tag":[[1]]}""")]
    [InlineData("""{"Tag":null}""")]
    [InlineData("""{"Lines":[1]}""")]
    [InlineData("""{"Paid":0}""")]
    [InlineData("""{"Paid":false,"Paid":true}""")]
    [InlineData("""{"Paid":false,"@Id":1}""")]
    [InlineData("""{"Data":"?"}""")]
    [InlineData("""{"Amount":"2"}""")]
    [InlineData("""{"Missing":true}""")]
    public void Wrong_JSON_shape_is_rejected(string json)
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(map, "{\"Order\":" + json + "}"));
    }
}

internal static class Wire
{
    internal static string ToJson(XmlJsonTranscoder map, string xml)
    {
        var bytes = new ArrayBufferWriter<byte>();
        map.XmlToJson(Encoding.UTF8.GetBytes(xml), bytes);
        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }

    internal static string ToXml(XmlJsonTranscoder map, string json)
    {
        var bytes = new ArrayBufferWriter<byte>();
        map.JsonToXml(Encoding.UTF8.GetBytes(json), bytes);
        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }
}

[XmlRoot("Order", Namespace = "urn:order")]
public sealed class Order
{
    [XmlAttribute("Id", Namespace = "urn:attrs")]
    public long Id { get; set; }
    public decimal Amount { get; set; }
    public double Tax { get; set; }
    public bool Paid { get; set; }
    public byte[]? Data { get; set; }
    public string? Note { get; set; }
    [XmlArrayItem("L", Namespace = "urn:line")]
    public List<Line> Lines { get; set; } = [];
    [XmlElement("Tag", IsUnwrapped = true)]
    public List<int> Tags { get; set; } = [];
    public string[] Names { get; set; } = [];
}

public sealed class Line
{
    [XmlAttribute("lang")]
    public string? Language { get; set; }
    [XmlText]
    public string? Description { get; set; }
}

public sealed class Forbidden
{
    public Forbidden() => throw new InvalidOperationException();
    public int Count { get => throw new InvalidOperationException(); set => throw new InvalidOperationException(); }
}

[XmlSerializable(typeof(Forbidden))]
[XmlSerializable(typeof(Order))]
[XmlSerializable(typeof(Line))]
public sealed partial class WireContext : XmlSerializerContext;
