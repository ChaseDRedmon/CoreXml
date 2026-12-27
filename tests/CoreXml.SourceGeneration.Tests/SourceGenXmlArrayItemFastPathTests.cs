using System.Buffers;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase(false)]
    [TestCase(true)]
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
        ctx.TrySerialize(typeof(FastArrayItemOrder), order, writer).ShouldBeTrue();
        writer.WrittenSpan.ToArray().ShouldBe(expectedBytes);

        ctx.TrySerializeToString(typeof(FastArrayItemOrder), order, out string? fastXml).ShouldBeTrue();
        fastXml.ShouldBe(expectedXml);

        // Verify expected wire tags and namespace reset on child of namespaced item
        if (!indented)
        {
            expectedXml.ShouldContain("<Line><Sku>SKU-1</Sku>",Shouldly.Case.Sensitive);
            expectedXml.ShouldContain("<Tag xmlns=\"urn:item\"><Sku xmlns=\"\">NS-1</Sku>",Shouldly.Case.Sensitive);
        }
        else
        {
            expectedXml.ShouldContain("<Line>\n",Shouldly.Case.Sensitive);
            expectedXml.ShouldContain("<Tag xmlns=\"urn:item\">\n",Shouldly.Case.Sensitive);
            expectedXml.ShouldContain("<Sku xmlns=\"\">NS-1</Sku>",Shouldly.Case.Sensitive);
        }
        expectedXml.ShouldContain("<Num>10</Num>",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("<Item xmlns=\"urn:only-ns\">alpha</Item>",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("<Item xmlns=\"urn:only-ns\" />",Shouldly.Case.Sensitive);

        // Verify source-gen fast-path TryDeserialize actually executes and round-trips identically
        ctx.TryDeserialize(typeof(FastArrayItemOrder), expectedBytes, out object? raw).ShouldBeTrue();
        var roundTrip = raw.ShouldBeOfType<FastArrayItemOrder>();
        roundTrip.OrderId.ShouldBe(order.OrderId);
        roundTrip.Numbers.ShouldBe(order.Numbers);
        roundTrip.OnlyNsStrings.ShouldBe(order.OnlyNsStrings);
        roundTrip.Lines.Count.ShouldBe(2);
        roundTrip.Lines[0].Sku.ShouldBe("SKU-1");
        roundTrip.Lines[0].UnitPrice.ShouldBe(9.95m);
        roundTrip.Lines[1].Sku.ShouldBe("SKU-2");
        roundTrip.NamespacedLines.ShouldHaveSingleItem();
        roundTrip.NamespacedLines[0].Sku.ShouldBe("NS-1");
        roundTrip.NamespacedLines[0].UnitPrice.ShouldBe(4.25m);
    }
    [TestCase(false)]
    [TestCase(true)]
    public void XmlArrayItem_soap_same_namespace_and_explicit_empty_unbind_execute_fast_path(bool indented)
    {
        var opts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        var ctx = new FastArrayItemContext(opts);
        var reflectionOpts = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
        var soap = CreateSoapOrder();

        byte[] expectedBytes = S.SerializeToUtf8Bytes(soap, reflectionOpts);
        string expectedXml = S.Serialize(soap, reflectionOpts);

        var writer = new ArrayBufferWriter<byte>();
        ctx.TrySerialize(typeof(FastSoapArrayOrder), soap, writer).ShouldBeTrue();
        writer.WrittenSpan.ToArray().ShouldBe(expectedBytes);

        // Same-namespace item suppresses redundant xmlns; explicit Namespace="" emits xmlns=""
        if (!indented)
            expectedXml.ShouldContain("<Lines><Line><Sku>SOAP-A</Sku>",Shouldly.Case.Sensitive);
        else
            expectedXml.ShouldContain("<Lines>\n    <Line>\n      <Sku>SOAP-A</Sku>",Shouldly.Case.Sensitive);
        expectedXml.ShouldNotContain("<Line xmlns=",Shouldly.Case.Sensitive);
        expectedXml.ShouldContain("<Entry xmlns=\"\">one</Entry>",Shouldly.Case.Sensitive);

        ctx.TryDeserialize(typeof(FastSoapArrayOrder), expectedBytes, out object? raw).ShouldBeTrue();
        var roundTrip = raw.ShouldBeOfType<FastSoapArrayOrder>();
        roundTrip.OrderId.ShouldBe(soap.OrderId);
        roundTrip.Lines.Count.ShouldBe(2);
        roundTrip.Lines[0].Sku.ShouldBe("SOAP-A");
        roundTrip.Lines[0].Quantity.ShouldBe(3);
        roundTrip.Lines[1].Sku.ShouldBe("SOAP-B");
        roundTrip.Lines[1].Quantity.ShouldBe(7);
        roundTrip.Unbound.ShouldBe(soap.Unbound);
    }

    [Test]
    public void XmlArrayItem_fourth_edition_and_option_guards_remain_strict()
    {
        var fifth = new FastFifthEditionArrayItemModel { Values = [1, 2] };
        var fifthCtx = new FastArrayItemContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fifth });
        var writer = new ArrayBufferWriter<byte>();
        fifthCtx.TrySerialize(typeof(FastFifthEditionArrayItemModel), fifth, writer).ShouldBeTrue();
        byte[] fifthBytes = writer.WrittenSpan.ToArray();
        Encoding.UTF8.GetString(fifthBytes).ShouldContain("<elem\u037F>1</elem\u037F>",Shouldly.Case.Sensitive);
        fifthCtx.TryDeserialize(typeof(FastFifthEditionArrayItemModel), fifthBytes, out object? decoded).ShouldBeTrue();
        decoded.ShouldBeOfType<FastFifthEditionArrayItemModel>().Values.ShouldBe([1, 2]);

        // Fourth edition must decline fast path and throw XmlProcessingException
        var fourthCtx = new FastArrayItemContext(new XmlSerializerOptions { XmlEdition = Xml10Edition.Fourth });
        fourthCtx.TrySerialize(typeof(FastFifthEditionArrayItemModel), fifth, new ArrayBufferWriter<byte>()).ShouldBeFalse();
        fourthCtx.TryDeserialize(typeof(FastFifthEditionArrayItemModel), fifthBytes, out _).ShouldBeFalse();
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Serialize(fifth, fourthCtx));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => S.Deserialize<FastFifthEditionArrayItemModel>(fifthBytes, fourthCtx));

        // UseCollectionPropertyNameAsItemName engages fast path with exact reflection parity
        var interopOpts = new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true };
        var interopCtx = new FastArrayItemContext(new XmlSerializerOptions { UseCollectionPropertyNameAsItemName = true });
        var interopOrder = CreateOrder();
        byte[] expectedInteropBytes = S.SerializeToUtf8Bytes(interopOrder, interopOpts);
        var interopWriter = new ArrayBufferWriter<byte>();
        interopCtx.TrySerialize(typeof(FastArrayItemOrder), interopOrder, interopWriter).ShouldBeTrue();
        interopWriter.WrittenSpan.ToArray().ShouldBe(expectedInteropBytes);
        interopCtx.TryDeserialize(typeof(FastArrayItemOrder), expectedInteropBytes, out object? interopDecoded).ShouldBeTrue();
        var interopRoundTrip = interopDecoded.ShouldBeOfType<FastArrayItemOrder>();
        interopRoundTrip.OrderId.ShouldBe(interopOrder.OrderId);
        interopRoundTrip.Numbers.ShouldBe(interopOrder.Numbers);
        interopRoundTrip.OnlyNsStrings.ShouldBe(interopOrder.OnlyNsStrings);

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
        defaultCtx.TrySerialize(typeof(FastArrayItemEdgeModel), edgeModel, edgeWriter).ShouldBeTrue();
        edgeWriter.WrittenSpan.ToArray().ShouldBe(expectedEdge);
        string edgeXml = Encoding.UTF8.GetString(expectedEdge);
        edgeXml.ShouldContain("<Row id=\"r1\" xmlns=\"urn:row\"><Value xmlns=\"\">42</Value></Row>",Shouldly.Case.Sensitive);
        edgeXml.ShouldContain("<Row xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns=\"urn:row\" />",Shouldly.Case.Sensitive);
        edgeXml.ShouldContain("<Item>7</Item><Item>8</Item>",Shouldly.Case.Sensitive);

        // Non-nil subset round-trips via fast-path TryDeserialize (including self-closing empty attributed row)
        var nonNilEdge = new FastArrayItemEdgeModel
        {
            Rows = [new FastAttributedRow { Id = "r1", Value = 42 }, new FastAttributedRow { Id = "r2", Value = 0 }],
            ResetToDefaultItem = [7, 8]
        };
        byte[] nonNilBytes = S.SerializeToUtf8Bytes(nonNilEdge, new XmlSerializerOptions { DefaultIgnoreCondition = XmlIgnoreCondition.WhenWritingDefault });
        Encoding.UTF8.GetString(nonNilBytes).ShouldContain("<Row id=\"r2\" xmlns=\"urn:row\" />",Shouldly.Case.Sensitive);
        defaultCtx.TryDeserialize(typeof(FastArrayItemEdgeModel), nonNilBytes, out object? edgeDecoded).ShouldBeTrue();
        var decodedEdge = edgeDecoded.ShouldBeOfType<FastArrayItemEdgeModel>();
        decodedEdge.Rows.Count.ShouldBe(2);
        decodedEdge.Rows[0]!.Id.ShouldBe("r1");
        decodedEdge.Rows[0]!.Value.ShouldBe(42);
        decodedEdge.Rows[1]!.Id.ShouldBe("r2");
        decodedEdge.Rows[1]!.Value.ShouldBe(0);
        decodedEdge.ResetToDefaultItem.ShouldBe([7, 8]);

        // [XmlText] + [XmlArrayItem] must NOT be admitted to fast-path read or write
        var badText = new InvalidTextArrayItemModel { Body = "hi" };
        defaultCtx.TrySerialize(typeof(InvalidTextArrayItemModel), badText, new ArrayBufferWriter<byte>()).ShouldBeFalse();
        defaultCtx.TryDeserialize(typeof(InvalidTextArrayItemModel), "<InvalidTextArrayItemModel>hi</InvalidTextArrayItemModel>"u8, out _).ShouldBeFalse();
    }
}
