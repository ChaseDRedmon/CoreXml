using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class FastArrayItemLine
{
    public string Sku { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed class FastArrayItemOrder
{
    public int OrderId { get; set; }

    [XmlArrayItem("Line")]
    public List<FastArrayItemLine> Lines { get; set; } = [];

    [XmlArrayItem("Num")]
    public int[] Numbers { get; set; } = [];

    [XmlArrayItem("Tag", Namespace = "urn:item")]
    public List<FastArrayItemLine> NamespacedLines { get; set; } = [];

    [XmlArrayItem(Namespace = "urn:only-ns")]
    public string[] OnlyNsStrings { get; set; } = [];
}

[XmlRoot("SoapOrder", Namespace = "http://tempuri.org/")]
public sealed class FastSoapArrayOrder
{
    [XmlElement("OrderId", Namespace = "http://tempuri.org/")]
    public int OrderId { get; set; }

    [XmlElement("Lines", Namespace = "http://tempuri.org/")]
    [XmlArrayItem("Line", Namespace = "http://tempuri.org/")]
    public List<FastSoapArrayLine> Lines { get; set; } = [];

    [XmlElement("Unbound", Namespace = "http://tempuri.org/")]
    [XmlArrayItem("Entry", Namespace = "")]
    public List<string> Unbound { get; set; } = [];
}

public sealed class FastSoapArrayLine
{
    [XmlElement("Sku", Namespace = "http://tempuri.org/")]
    public string Sku { get; set; } = string.Empty;

    [XmlElement("Quantity", Namespace = "http://tempuri.org/")]
    public int Quantity { get; set; }
}

public sealed class FastFifthEditionArrayItemModel
{
    [XmlArrayItem("elem\u037F")]
    public List<int> Values { get; set; } = [];
}

public sealed class FastAttributedRow
{
    [XmlAttribute("id")]
    public string Id { get; set; } = string.Empty;
    public int Value { get; set; }
}

public sealed class FastArrayItemEdgeModel
{
    [XmlArrayItem("Row", Namespace = "urn:row")]
    public List<FastAttributedRow?> Rows { get; set; } = [];

    [XmlArrayItem("Ignored", ElementName = null)]
    public List<int> ResetToDefaultItem { get; set; } = [];
}

public sealed class InvalidTextArrayItemModel
{
    [XmlText]
    [XmlArrayItem("bad")]
    public string Body { get; set; } = string.Empty;
}

[XmlSerializable(typeof(FastArrayItemOrder))]
[XmlSerializable(typeof(FastArrayItemLine))]
[XmlSerializable(typeof(FastSoapArrayOrder))]
[XmlSerializable(typeof(FastSoapArrayLine))]
[XmlSerializable(typeof(FastFifthEditionArrayItemModel))]
[XmlSerializable(typeof(FastAttributedRow))]
[XmlSerializable(typeof(FastArrayItemEdgeModel))]
[XmlSerializable(typeof(InvalidTextArrayItemModel))]
public partial class FastArrayItemContext : XmlSerializerContext
{
}

public sealed class SourceGenXmlArrayItemFastPathTests
{
    private static FastArrayItemOrder CreateOrder() => new()
    {
        OrderId = 101,
        Lines =
        [
            new FastArrayItemLine { Sku = "SKU-1", Quantity = 2, UnitPrice = 9.95m },
            new FastArrayItemLine { Sku = "SKU-2", Quantity = 5, UnitPrice = 1.50m }
        ],
        Numbers = [10, -20, 30],
        NamespacedLines =
        [
            new FastArrayItemLine { Sku = "NS-1", Quantity = 1, UnitPrice = 4.25m }
        ],
        OnlyNsStrings = ["alpha", "", "beta<&>"]
    };

    private static FastSoapArrayOrder CreateSoapOrder() => new()
    {
        OrderId = 202,
        Lines =
        [
            new FastSoapArrayLine { Sku = "SOAP-A", Quantity = 3 },
            new FastSoapArrayLine { Sku = "SOAP-B", Quantity = 7 }
        ],
        Unbound = ["one", "two"]
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XmlArrayItem_unnamespaced_and_mixed_namespaces_execute_fast_path_read_and_write(bool indented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        var ctx = new FastArrayItemContext(opts);
        var reflectionOpts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        var order = CreateOrder();

        byte[] expectedBytes = S.SerializeToUtf8Bytes(order, reflectionOpts);
        string expectedXml = S.Serialize(order, reflectionOpts);

        // Verify source-gen fast-path TrySerialize & TrySerializeToString actually execute
        var writer = new ArrayBufferWriter<byte>();
        Assert.True(ctx.TrySerialize(typeof(FastArrayItemOrder), order, writer));
        Assert.Equal(expectedBytes, writer.WrittenSpan.ToArray());

        Assert.True(ctx.TrySerializeToString(typeof(FastArrayItemOrder), order, out string? fastXml));
        Assert.Equal(expectedXml, fastXml);

        // Verify expected wire tags and namespace reset on child of namespaced item
        if (!indented)
        {
            Assert.Contains("<Line><Sku>SKU-1</Sku>", expectedXml, StringComparison.Ordinal);
            Assert.Contains("<Tag xmlns=\"urn:item\"><Sku xmlns=\"\">NS-1</Sku>", expectedXml, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("<Line>\n", expectedXml, StringComparison.Ordinal);
            Assert.Contains("<Tag xmlns=\"urn:item\">\n", expectedXml, StringComparison.Ordinal);
            Assert.Contains("<Sku xmlns=\"\">NS-1</Sku>", expectedXml, StringComparison.Ordinal);
        }
        Assert.Contains("<Num>10</Num>", expectedXml, StringComparison.Ordinal);
        Assert.Contains("<Item xmlns=\"urn:only-ns\">alpha</Item>", expectedXml, StringComparison.Ordinal);
        Assert.Contains("<Item xmlns=\"urn:only-ns\" />", expectedXml, StringComparison.Ordinal);

        // Verify source-gen fast-path TryDeserialize actually executes and round-trips identically
        Assert.True(ctx.TryDeserialize(typeof(FastArrayItemOrder), expectedBytes, out object? raw));
        var roundTrip = Assert.IsType<FastArrayItemOrder>(raw);
        Assert.Equal(order.OrderId, roundTrip.OrderId);
        Assert.Equal(order.Numbers, roundTrip.Numbers);
        Assert.Equal(order.OnlyNsStrings, roundTrip.OnlyNsStrings);
        Assert.Equal(2, roundTrip.Lines.Count);
        Assert.Equal("SKU-1", roundTrip.Lines[0].Sku);
        Assert.Equal(9.95m, roundTrip.Lines[0].UnitPrice);
        Assert.Equal("SKU-2", roundTrip.Lines[1].Sku);
        Assert.Single(roundTrip.NamespacedLines);
        Assert.Equal("NS-1", roundTrip.NamespacedLines[0].Sku);
        Assert.Equal(4.25m, roundTrip.NamespacedLines[0].UnitPrice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void XmlArrayItem_soap_same_namespace_and_explicit_empty_unbind_execute_fast_path(bool indented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        var ctx = new FastArrayItemContext(opts);
        var reflectionOpts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        var soap = CreateSoapOrder();

        byte[] expectedBytes = S.SerializeToUtf8Bytes(soap, reflectionOpts);
        string expectedXml = S.Serialize(soap, reflectionOpts);

        var writer = new ArrayBufferWriter<byte>();
        Assert.True(ctx.TrySerialize(typeof(FastSoapArrayOrder), soap, writer));
        Assert.Equal(expectedBytes, writer.WrittenSpan.ToArray());

        // Same-namespace item suppresses redundant xmlns; explicit Namespace="" emits xmlns=""
        if (!indented)
            Assert.Contains("<Lines><Line><Sku>SOAP-A</Sku>", expectedXml, StringComparison.Ordinal);
        else
            Assert.Contains("<Lines>\n    <Line>\n      <Sku>SOAP-A</Sku>", expectedXml, StringComparison.Ordinal);
        Assert.DoesNotContain("<Line xmlns=", expectedXml, StringComparison.Ordinal);
        Assert.Contains("<Entry xmlns=\"\">one</Entry>", expectedXml, StringComparison.Ordinal);

        Assert.True(ctx.TryDeserialize(typeof(FastSoapArrayOrder), expectedBytes, out object? raw));
        var roundTrip = Assert.IsType<FastSoapArrayOrder>(raw);
        Assert.Equal(soap.OrderId, roundTrip.OrderId);
        Assert.Equal(2, roundTrip.Lines.Count);
        Assert.Equal("SOAP-A", roundTrip.Lines[0].Sku);
        Assert.Equal(3, roundTrip.Lines[0].Quantity);
        Assert.Equal("SOAP-B", roundTrip.Lines[1].Sku);
        Assert.Equal(7, roundTrip.Lines[1].Quantity);
        Assert.Equal(soap.Unbound, roundTrip.Unbound);
    }

    [Fact]
    public void XmlArrayItem_fourth_edition_and_option_guards_remain_strict()
    {
        var fifth = new FastFifthEditionArrayItemModel { Values = [1, 2] };
        var fifthCtx = new FastArrayItemContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth });
        var writer = new ArrayBufferWriter<byte>();
        Assert.True(fifthCtx.TrySerialize(typeof(FastFifthEditionArrayItemModel), fifth, writer));
        byte[] fifthBytes = writer.WrittenSpan.ToArray();
        Assert.Contains("<elem\u037F>1</elem\u037F>", Encoding.UTF8.GetString(fifthBytes), StringComparison.Ordinal);
        Assert.True(fifthCtx.TryDeserialize(typeof(FastFifthEditionArrayItemModel), fifthBytes, out object? decoded));
        Assert.Equal([1, 2], Assert.IsType<FastFifthEditionArrayItemModel>(decoded).Values);

        // Fourth edition must decline fast path and throw XmlProcessingException
        var fourthCtx = new FastArrayItemContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        Assert.False(fourthCtx.TrySerialize(typeof(FastFifthEditionArrayItemModel), fifth, new ArrayBufferWriter<byte>()));
        Assert.False(fourthCtx.TryDeserialize(typeof(FastFifthEditionArrayItemModel), fifthBytes, out _));
        Assert.Throws<XmlProcessingException>(() => S.Serialize(fifth, fourthCtx));
        Assert.Throws<XmlProcessingException>(() => S.Deserialize<FastFifthEditionArrayItemModel>(fifthBytes, fourthCtx));

        // UseCollectionPropertyNameAsItemName engages fast path with exact reflection parity
        var interopOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        var interopCtx = new FastArrayItemContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true });
        var interopOrder = CreateOrder();
        byte[] expectedInteropBytes = S.SerializeToUtf8Bytes(interopOrder, interopOpts);
        var interopWriter = new ArrayBufferWriter<byte>();
        Assert.True(interopCtx.TrySerialize(typeof(FastArrayItemOrder), interopOrder, interopWriter));
        Assert.Equal(expectedInteropBytes, interopWriter.WrittenSpan.ToArray());
        Assert.True(interopCtx.TryDeserialize(typeof(FastArrayItemOrder), expectedInteropBytes, out object? interopDecoded));
        var interopRoundTrip = Assert.IsType<FastArrayItemOrder>(interopDecoded);
        Assert.Equal(interopOrder.OrderId, interopRoundTrip.OrderId);
        Assert.Equal(interopOrder.Numbers, interopRoundTrip.Numbers);
        Assert.Equal(interopOrder.OnlyNsStrings, interopRoundTrip.OnlyNsStrings);

        // Attribute-bearing item model, self-closing empty item, nil item, and ElementName=null reset
        var edgeModel = new FastArrayItemEdgeModel
        {
            Rows =
            [
                new FastAttributedRow { Id = "r1", Value = 42 },
                new FastAttributedRow { Id = "r2", Value = 0 },
                null
            ],
            ResetToDefaultItem = [7, 8]
        };
        var defaultCtx = new FastArrayItemContext(new XmlSerializerOptions());
        byte[] expectedEdge = S.SerializeToUtf8Bytes(edgeModel);
        var edgeWriter = new ArrayBufferWriter<byte>();
        Assert.True(defaultCtx.TrySerialize(typeof(FastArrayItemEdgeModel), edgeModel, edgeWriter));
        Assert.Equal(expectedEdge, edgeWriter.WrittenSpan.ToArray());
        string edgeXml = Encoding.UTF8.GetString(expectedEdge);
        Assert.Contains("<Row id=\"r1\" xmlns=\"urn:row\"><Value xmlns=\"\">42</Value></Row>", edgeXml, StringComparison.Ordinal);
        Assert.Contains("<Row xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns=\"urn:row\" />", edgeXml, StringComparison.Ordinal);
        Assert.Contains("<Item>7</Item><Item>8</Item>", edgeXml, StringComparison.Ordinal);

        // Non-nil subset round-trips via fast-path TryDeserialize (including self-closing empty attributed row)
        var nonNilEdge = new FastArrayItemEdgeModel
        {
            Rows = [new FastAttributedRow { Id = "r1", Value = 42 }, new FastAttributedRow { Id = "r2", Value = 0 }],
            ResetToDefaultItem = [7, 8]
        };
        byte[] nonNilBytes = S.SerializeToUtf8Bytes(nonNilEdge, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        Assert.Contains("<Row id=\"r2\" xmlns=\"urn:row\" />", Encoding.UTF8.GetString(nonNilBytes), StringComparison.Ordinal);
        Assert.True(defaultCtx.TryDeserialize(typeof(FastArrayItemEdgeModel), nonNilBytes, out object? edgeDecoded));
        var decodedEdge = Assert.IsType<FastArrayItemEdgeModel>(edgeDecoded);
        Assert.Equal(2, decodedEdge.Rows.Count);
        Assert.Equal("r1", decodedEdge.Rows[0]!.Id);
        Assert.Equal(42, decodedEdge.Rows[0]!.Value);
        Assert.Equal("r2", decodedEdge.Rows[1]!.Id);
        Assert.Equal(0, decodedEdge.Rows[1]!.Value);
        Assert.Equal([7, 8], decodedEdge.ResetToDefaultItem);

        // [XmlText] + [XmlArrayItem] must NOT be admitted to fast-path read or write
        var badText = new InvalidTextArrayItemModel { Body = "hi" };
        Assert.False(defaultCtx.TrySerialize(typeof(InvalidTextArrayItemModel), badText, new ArrayBufferWriter<byte>()));
        Assert.False(defaultCtx.TryDeserialize(typeof(InvalidTextArrayItemModel), "<InvalidTextArrayItemModel>hi</InvalidTextArrayItemModel>"u8, out _));
    }
}
