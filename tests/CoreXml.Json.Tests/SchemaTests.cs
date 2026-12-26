using System.Buffers;
using System.Text;
using System.Text.Json;
using CoreXml;
using CoreXml.Json;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Json.Tests;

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
    [TestCase("reflection")]
    [TestCase("context")]
    [TestCase("metadata")]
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
        order.GetProperty("@id").GetInt64().ShouldBe(long.MaxValue);
        order.GetProperty("paid").GetBoolean().ShouldBeTrue();
        order.GetProperty("tax").GetDouble().ShouldBe(-125);
        order.GetProperty("amount").GetDecimal().ShouldBe(12.450m);
        order.GetProperty("data").GetBytesFromBase64().ShouldBe(new byte[] { 1, 2, 3 });
        order.GetProperty("note").ValueKind.ShouldBe(JsonValueKind.Null);
        order.GetProperty("tag").EnumerateArray().ShouldHaveSingleItem().GetInt32().ShouldBe(7);
        order.GetProperty("names").EnumerateArray().ShouldHaveSingleItem().GetString().ShouldBe("a");
        JsonElement line = order.GetProperty("lines").EnumerateArray().ShouldHaveSingleItem();
        line.GetProperty("@lang").GetString().ShouldBe("fr");
        line.GetProperty("#text").GetString().ShouldBe("héllo & 😀");

        string xml = Wire.ToXml(map, json);
        XElement emitted = XElement.Parse(xml);
        emitted.Name.ShouldBe(XName.Get("Order", "urn:order"));
        ((long)emitted.Attribute(XName.Get("Id", "urn:attrs"))!).ShouldBe(long.MaxValue);
        emitted.Element("Lines")!.Element(XName.Get("L", "urn:line"))!.Value.ShouldBe("héllo & 😀");
        emitted.Element("Note")!.Attribute(XName.Get("nil", "http://www.w3.org/2001/XMLSchema-instance"))!.Value.ShouldBe("true");
        Wire.ToJson(map, xml).ShouldBe(json);
        Order parsed = XmlSerializer.Deserialize<Order>(xml, WireContext.Default)!;
        parsed.Tags.ShouldBe(new[] { 7 });
        parsed.Names.ShouldBe(new[] { "a" });
        parsed.Note.ShouldBeNull();
    }

    [Test]
    public void Model_constructors_and_accessors_are_never_dispatched()
    {
        var map = XmlJsonTranscoder.FromContext<Forbidden>(WireContext.Default);
        const string Xml = "<Forbidden><Count>5</Count></Forbidden>";
        const string Json = """{"Forbidden":{"Count":5}}""";
        Wire.ToJson(map, Xml).ShouldBe(Json);
        Wire.ToXml(map, Json).ShouldBe(Xml);
        var contract = new XmlTypeInfo<Forbidden>("X", () => throw new InvalidOperationException(),
            [new XmlPropertyInfo("N", typeof(int), _ => throw new InvalidOperationException(),
                (_, _) => throw new InvalidOperationException(), isRequired: true)]);
        var explicitMap = XmlJsonTranscoder.FromMetadata(contract);
        Wire.ToJson(explicitMap, "<X><N>1</N></X>").ShouldBe("""{"X":{"N":1}}""");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(explicitMap, "<X/>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(explicitMap, """{"X":{}}"""));
    }

    [Test]
    public void Adjacent_unwrapped_items_and_empty_wrappers_are_distinct()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        const string Json = """{"Order":{"Lines":[],"Tag":[1,2,3]}}""";
        string xml = Wire.ToXml(map, Json);
        Wire.ToJson(map, xml).ShouldBe(Json);
        XElement.Parse(xml).Elements("Tag").Count().ShouldBe(3);
    }
    [TestCase("<Tag>2147483648</Tag>")]
    [TestCase("<Tag>1junk</Tag>")]
    [TestCase("<Tag>1</Tag><Names/><Tag>2</Tag>")]
    [TestCase("<Tag>5</Tag><Paid>True</Paid>")]
    [TestCase("<Paid>1</Paid><Paid>0</Paid>")]
    [TestCase("<Paid xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'/>")]
    [TestCase("<Note xmlns:x='http://www.w3.org/2001/XMLSchema-instance' x:nil='true'>s</Note>")]
    [TestCase("<Amount>1.2no</Amount>")]
    [TestCase("<Tax>Infinity</Tax>")]
    [TestCase("<Tax>NaN</Tax>")]
    [TestCase("<Lines><L>bad namespace</L></Lines>")]
    [TestCase("<Data>a!b</Data>")]
    [TestCase("<Unknown/>")]
    public void Wrong_XML_shape_is_rejected(string content)
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(map, "<r:Order xmlns:r='urn:order'>" + content + "</r:Order>"));
    }
    [TestCase("""{"Tag":1}""")]
    [TestCase("""{"Tag":[null]}""")]
    [TestCase("""{"Tag":[2147483648]}""")]
    [TestCase("""{"Tag":[[1]]}""")]
    [TestCase("""{"Tag":null}""")]
    [TestCase("""{"Lines":[1]}""")]
    [TestCase("""{"Paid":0}""")]
    [TestCase("""{"Paid":false,"Paid":true}""")]
    [TestCase("""{"Paid":false,"@Id":1}""")]
    [TestCase("""{"Data":"?"}""")]
    [TestCase("""{"Amount":"2"}""")]
    [TestCase("""{"Missing":true}""")]
    public void Wrong_JSON_shape_is_rejected(string json)
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map, "{\"Order\":" + json + "}"));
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
