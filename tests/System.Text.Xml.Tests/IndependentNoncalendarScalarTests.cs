using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IndependentNoncalendarScalarTests
{
    // Independent literal/value oracles; no expected text is produced by XmlConvert or Scalar.
    // Authority: pinned XmlConvert.cs SHA-256
    // 05c769b440401b2f15f2bf2f9582be1ffa1e8b7f5dd820d72234bdb9cbbd9368,
    // lines 606-740, 798-803, 954-1018 and 1260-1264.
    [Theory]
    [InlineData(0x00000000, "0")]
    [InlineData(int.MinValue, "-0")]
    [InlineData(0x3fc00000, "1.5")]
    [InlineData(0x00000001, "1E-45")]
    [InlineData(0x7f7fffff, "3.4028235E+38")]
    [InlineData(-8388609, "-3.4028235E+38")]
    [InlineData(0x7f800000, "INF")]
    [InlineData(-8388608, "-INF")]
    public void Single_literal_wire_and_exact_bits(int bits, string text)
    {
        float value = BitConverter.Int32BitsToSingle(bits);
        CheckRoot(value, "Single", text, read => Assert.Equal(bits, BitConverter.SingleToInt32Bits(read)));
    }

    [Theory]
    [InlineData(0L, "0")]
    [InlineData(long.MinValue, "-0")]
    [InlineData(0x3ff8000000000000L, "1.5")]
    [InlineData(1L, "5E-324")]
    [InlineData(0x7fefffffffffffffL, "1.7976931348623157E+308")]
    [InlineData(-4503599627370497L, "-1.7976931348623157E+308")]
    [InlineData(0x7ff0000000000000L, "INF")]
    [InlineData(-4503599627370496L, "-INF")]
    public void Double_literal_wire_and_exact_bits(long bits, string text)
    {
        double value = BitConverter.Int64BitsToDouble(bits);
        CheckRoot(value, "Double", text, read => Assert.Equal(bits, BitConverter.DoubleToInt64Bits(read)));
    }

    [Fact]
    public void NaN_uses_XML_spelling_without_promising_payload_or_sign()
    {
        CheckRoot(float.NaN, "Single", "NaN", read => Assert.True(float.IsNaN(read)));
        CheckRoot(double.NaN, "Double", "NaN", read => Assert.True(double.IsNaN(read)));
    }

    [Theory]
    [InlineData(" \t\r\n+1.25e+2 \r\n", 125)]
    [InlineData("-2.5E-1", -0.25)]
    public void Floating_exponents_and_XML_whitespace_have_independent_value_oracles(string text, double expected)
    {
        Assert.Equal(BitConverter.SingleToInt32Bits((float)expected),
            BitConverter.SingleToInt32Bits(Serializer.Deserialize<float>("<Single>" + text + "</Single>")));
        Assert.Equal(BitConverter.DoubleToInt64Bits(expected),
            BitConverter.DoubleToInt64Bits(Serializer.Deserialize<double>("<Double>" + text + "</Double>")));
    }

    [Theory]
    [InlineData(0, 0, 0, false, 0, "0")]
    [InlineData(12300, 0, 0, false, 4, "1.2300")]
    [InlineData(12300, 0, 0, true, 4, "-1.2300")]
    [InlineData(1, 0, 0, false, 28, "0.0000000000000000000000000001")]
    [InlineData(-1, -1, -1, false, 0, "79228162514264337593543950335")]
    [InlineData(-1, -1, -1, true, 0, "-79228162514264337593543950335")]
    public void Decimal_preserves_scale_and_value(int low, int mid, int high, bool negative, byte scale, string text)
    {
        decimal value = new(low, mid, high, negative, scale);
        CheckRoot(value, "Decimal", text, read => Assert.Equal(decimal.GetBits(value), decimal.GetBits(read)));
    }

    [Fact]
    public void Decimal_ordinary_signed_input_preserves_trailing_zero_scale()
    {
        decimal read = Serializer.Deserialize<decimal>("<Decimal> \t+001.2300 \r\n</Decimal>");
        Assert.Equal(new[] { 12300, 0, 0, 4 << 16 }, decimal.GetBits(read));
        Assert.Equal("<Decimal>1.2300</Decimal>", Serializer.Serialize(read));
    }

    private static Guid ExpectedGuid => new(0x00112233, 0x4455, 0x6677, 0x88, 0x99, 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff);
    private const string GuidText = "00112233-4455-6677-8899-aabbccddeeff";

    [Theory]
    [InlineData(GuidText)]
    [InlineData("00112233445566778899AABBCCDDEEFF")]
    [InlineData("{00112233-4455-6677-8899-AABBCCDDEEFF}")]
    [InlineData("(00112233-4455-6677-8899-aabbccddeeff)")]
    public void Guid_ordinary_alternate_spellings_parse_to_independent_components(string text)
    {
        Assert.Equal(ExpectedGuid, Serializer.Deserialize<Guid>("<Guid>" + text + "</Guid>"));
        CheckRoot(ExpectedGuid, "Guid", GuidText, read => Assert.Equal(ExpectedGuid, read));
    }

    [Fact]
    public void Reflection_and_explicit_metadata_share_literal_attribute_and_element_values()
    {
        var value = new IndependentNoncalendarModel { Single = -1.5f, Double = double.NegativeInfinity,
            Decimal = 1.2300m, Guid = ExpectedGuid };
        const string wire = "<noncalendar s=\"-1.5\"><d>-INF</d><m>1.2300</m><g>" + GuidText + "</g></noncalendar>";
        Assert.Equal(wire, Serializer.Serialize(value));
        CheckMembers(Serializer.Deserialize<IndependentNoncalendarModel>(wire)!);
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        var info = new XmlTypeInfo<IndependentNoncalendarModel>("noncalendar", () => new(), [
            new XmlPropertyInfo("s", typeof(float), o => ((IndependentNoncalendarModel)o).Single,
                (o, v) => ((IndependentNoncalendarModel)o).Single = (float)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("d", typeof(double), o => ((IndependentNoncalendarModel)o).Double,
                (o, v) => ((IndependentNoncalendarModel)o).Double = (double)v!),
            new XmlPropertyInfo("m", typeof(decimal), o => ((IndependentNoncalendarModel)o).Decimal,
                (o, v) => ((IndependentNoncalendarModel)o).Decimal = (decimal)v!),
            new XmlPropertyInfo("g", typeof(Guid), o => ((IndependentNoncalendarModel)o).Guid,
                (o, v) => ((IndependentNoncalendarModel)o).Guid = (Guid)v!)
        ]);
        Assert.Equal(wire, Serializer.Serialize(value, options, info));
        CheckMembers(Serializer.Deserialize(wire, options, info)!);
    }

    private static void CheckMembers(IndependentNoncalendarModel read)
    {
        Assert.Equal(-1.5f, read.Single);
        Assert.Equal(double.NegativeInfinity, read.Double);
        Assert.Equal(new[] { 12300, 0, 0, 4 << 16 }, decimal.GetBits(read.Decimal));
        Assert.Equal(ExpectedGuid, read.Guid);
    }

    [Fact]
    public void Numeric_wire_and_parse_ignore_current_decimal_separator_and_sign()
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = culture;
            CheckRoot(-1.5f, "Single", "-1.5", read => Assert.Equal(-1.5f, read));
            CheckRoot(-1.5d, "Double", "-1.5", read => Assert.Equal(-1.5d, read));
            CheckRoot(-1.2300m, "Decimal", "-1.2300", read =>
                Assert.Equal(new[] { 12300, 0, 0, unchecked((int)0x80040000) }, decimal.GetBits(read)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public async Task Async_scalar_and_list_reads_use_the_same_literal_value_oracles()
    {
        await CheckAsync<float>("Single", "-0", read => Assert.Equal(int.MinValue, BitConverter.SingleToInt32Bits(read)));
        await CheckAsync<double>("Double", "5E-324", read => Assert.Equal(1L, BitConverter.DoubleToInt64Bits(read)));
        await CheckAsync<float>("Single", "INF", read => Assert.Equal(float.PositiveInfinity, read));
        await CheckAsync<double>("Double", "-INF", read => Assert.Equal(double.NegativeInfinity, read));
        await CheckAsync<float>("Single", "NaN", read => Assert.True(float.IsNaN(read)));
        await CheckAsync<double>("Double", "NaN", read => Assert.True(double.IsNaN(read)));
        await CheckAsync<decimal>("Decimal", "1.2300", read =>
            Assert.Equal(new[] { 12300, 0, 0, 4 << 16 }, decimal.GetBits(read)));
        await CheckAsync<Guid>("Guid", GuidText, read => Assert.Equal(ExpectedGuid, read));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1,000")]
    [InlineData("1e")]
    public void Ordinary_malformed_numeric_text_throws_FormatException(string text)
    {
        Assert.Throws<FormatException>(() => Serializer.Deserialize<float>("<Single>" + text + "</Single>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<double>("<Double>" + text + "</Double>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<decimal>("<Decimal>" + text + "</Decimal>"));
    }

    [Fact]
    public void Decimal_exponent_and_overflow_and_invalid_Guid_retain_exception_categories()
    {
        Assert.Throws<FormatException>(() => Serializer.Deserialize<decimal>("<Decimal>1e2</Decimal>"));
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<decimal>("<Decimal>79228162514264337593543950336</Decimal>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<Guid>("<Guid>not-a-guid</Guid>"));
    }

    private static void CheckRoot<T>(T value, string root, string text, Action<T> check) where T : struct
    {
        string wire = "<" + root + ">" + text + "</" + root + ">";
        Assert.Equal(wire, Serializer.Serialize(value));
        Assert.Equal(wire, Serializer.Serialize(value, typeof(T)));
        Assert.Equal(Encoding.UTF8.GetBytes(wire), Serializer.SerializeToUtf8Bytes(value));
        check(Serializer.Deserialize<T>(wire));
        check((T)Serializer.Deserialize(wire, typeof(T))!);
    }

    private static async Task CheckAsync<T>(string root, string text, Action<T> check) where T : struct
    {
        using var scalar = new MemoryStream(Encoding.UTF8.GetBytes("<" + root + ">" + text + "</" + root + ">"));
        check(await Serializer.DeserializeAsync<T>(scalar));
        using var list = new MemoryStream(Encoding.UTF8.GetBytes("<List><Item>" + text + "</Item></List>"));
        int count = 0;
        await foreach (var item in Serializer.DeserializeAsyncEnumerable<T>(list))
        {
            check(item);
            count++;
        }
        Assert.Equal(1, count);
    }
}

[XmlRoot("noncalendar")]
public sealed class IndependentNoncalendarModel
{
    [XmlAttribute("s")] public float Single { get; set; }
    [XmlElement("d")] public double Double { get; set; }
    [XmlElement("m")] public decimal Decimal { get; set; }
    [XmlElement("g")] public Guid Guid { get; set; }
}
