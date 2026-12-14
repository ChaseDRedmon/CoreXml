using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

[XmlRoot("Order")]
public sealed class StreamingNumberOrder
{
    public long Id { get; set; }
    [XmlElement("Qty", IsUnwrapped = true)] public List<int> Quantities { get; set; } = [];
    public decimal Price { get; set; }
    public int? Optional { get; set; }
    public string Label { get; set; } = "";
}

[XmlSerializable(typeof(StreamingNumberOrder))]
public sealed partial class StreamingNumberContext : XmlSerializerContext;

public sealed partial class MemoryBackedStreamsTests
{
    private static async Task<StreamingNumberOrder> ReadOrder(string xml, bool generated, params int[] segments)
    {
        var reader = SegmentedTextPipe(xml, segments);
        try
        {
            return (generated
                ? await Serializer.DeserializeAsync<StreamingNumberOrder>(reader, StreamingNumberContext.Default)
                : await Serializer.DeserializeAsync<StreamingNumberOrder>(reader))!;
        }
        finally { await reader.CompleteAsync(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Streaming_numbers_keep_signs_bounds_and_scale_at_every_byte_boundary(bool generated)
    {
        const string xml = "<Order><Id>\t-9223372036854775808\n</Id><Qty> +2147483647 </Qty>" +
            "<Qty>-2147483648</Qty><Price>-0.000</Price><Optional>003</Optional><Label>004</Label></Order>";
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = culture;
            for (int split = 1; split < xml.Length; split++)
            {
                // BuildSegmentedSequence prefixes two discarded bytes and inserts empty segments.
                var order = await ReadOrder(xml, generated, split + 2, 65536);
                Assert.Equal(long.MinValue, order.Id);
                Assert.Equal(new[] { int.MaxValue, int.MinValue }, order.Quantities);
                Assert.Equal(decimal.GetBits(new decimal(0, 0, 0, true, 3)), decimal.GetBits(order.Price));
                Assert.Equal(3, order.Optional);
                Assert.Equal("004", order.Label);
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(".7250")]
    [InlineData("+1.")]
    [InlineData(" \t-71.000\n")]
    [InlineData("79228162514264337593543950335")]
    [InlineData("0.123456789012345678901234567895")]
    public async Task Streaming_decimal_matches_the_invariant_string_parser_bit_for_bit(string text)
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint |
            NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite;
        int[] bits = decimal.GetBits(decimal.Parse(text, style, CultureInfo.InvariantCulture));
        foreach (bool generated in new[] { true, false })
        {
            string xml = $"<Order><Price>{text}</Price></Order>";
            Assert.Equal(bits, decimal.GetBits((await ReadOrder(xml, generated, 9, 65536)).Price));
            Assert.Equal(bits, decimal.GetBits((await ReadOrder(xml, generated, 1)).Price));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Streaming_numbers_handle_escaped_or_interrupted_values_and_reused_frames(bool generated)
    {
        string xml = "<Order xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance'>" +
            "<Id><![CDATA[+9223372036854775807]]></Id><Qty>0</Qty><Qty>1<!--x-->2</Qty>" +
            "<Qty>3<?more?>4</Qty><Qty>&#x35;6</Qty><Qty>7<![CDATA[8]]></Qty>" +
            $"<Qty>{new string('0', 129)}91</Qty><Qty>\r\n-11</Qty><Qty>+12</Qty>" +
            "<Price>10&#46;25</Price><Optional xsi:nil='true'/><Label>001</Label></Order>";
        foreach (int chunk in new[] { 65536, 17, 1 })
        {
            var order = await ReadOrder(xml, generated, 9, chunk, chunk);
            Assert.Equal(long.MaxValue, order.Id);
            Assert.Equal(new[] { 0, 12, 34, 56, 78, 91, -11, 12 }, order.Quantities);
            Assert.Equal(10.25m, order.Price);
            Assert.Null(order.Optional);
            Assert.Equal("001", order.Label);
        }
    }

    [Theory]
    [InlineData("<Id>9223372036854775808</Id>", typeof(OverflowException))]
    [InlineData("<Qty>-2147483649</Qty>", typeof(OverflowException))]
    [InlineData("<Price>79228162514264337593543950336</Price>", typeof(OverflowException))]
    [InlineData("<Price>1e2</Price>", typeof(FormatException))]
    [InlineData("<Price>1,001.75</Price>", typeof(FormatException))]
    [InlineData("<Qty>1.0</Qty>", typeof(FormatException))]
    [InlineData("<Qty>\u00A01</Qty>", typeof(FormatException))]
    [InlineData("<Qty/>", typeof(FormatException))]
    [InlineData("<Qty>2147483648</Price>", typeof(XmlProcessingException))]
    [InlineData("<Price>x</Qty>", typeof(XmlProcessingException))]
    [InlineData("<Price>12.00</Other>", typeof(XmlProcessingException))]
    [InlineData("<Id>1</Id><Qty>24</Qty><", typeof(XmlProcessingException))]
    public async Task Streaming_numbers_preserve_exception_class_and_markup_precedence(string body, Type expected)
    {
        foreach (bool generated in new[] { true, false })
        {
            string xml = $"<Order>{body}</Order>";
            await Assert.ThrowsAsync(expected, () => ReadOrder(xml, generated, 9, 65536));
            await Assert.ThrowsAsync(expected, () => ReadOrder(xml, generated, 1));
            Assert.Equal(5m, (await ReadOrder("<Order><Price>5</Price></Order>", generated, 9, 65536)).Price);
        }
    }

    [Fact]
    public async Task Streaming_numbers_still_charge_the_entire_document_and_wait_for_the_end_tag()
    {
        const string xml = "<Order><Qty>0000000001</Qty></Order>";
        var reader = SegmentedTextPipe(xml, 9, 65536);
        try
        {
            var options = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 };
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                Serializer.DeserializeAsync<StreamingNumberOrder>(reader, options).AsTask());
        }
        finally { await reader.CompleteAsync(); }

        var pipe = new Pipe();
        using var cancellation = new CancellationTokenSource();
        try
        {
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("<Order><Price>17.25</"));
            var pending = Serializer.DeserializeAsync<StreamingNumberOrder>(
                pipe.Reader, StreamingNumberContext.Default, cancellation.Token);
            Assert.False(pending.IsCompleted);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
            await pipe.Reader.CompleteAsync();
        }
    }
}
