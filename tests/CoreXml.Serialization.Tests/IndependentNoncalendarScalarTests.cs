using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IndependentNoncalendarScalarTests
{
    [TestCase(0x00000000,"0")]
    [TestCase(int.MinValue,"-0")]
    [TestCase(0x3fc00000,"1.5")]
    [TestCase(0x00000001,"1E-45")]
    [TestCase(0x7f7fffff,"3.4028235E+38")]
    [TestCase(-8388609,"-3.4028235E+38")]
    [TestCase(0x7f800000,"INF")]
    [TestCase(-8388608,"-INF")]
    public void Single_literal_wire_and_exact_bits(int bits, string text)
    {
        float value = BitConverter.Int32BitsToSingle(bits);
        CheckRoot(value, "Single", text, read => BitConverter.SingleToInt32Bits(read).ShouldBe(bits));
    }
    [TestCase(0L,"0")]
    [TestCase(long.MinValue,"-0")]
    [TestCase(0x3ff8000000000000L,"1.5")]
    [TestCase(1L,"5E-324")]
    [TestCase(0x7fefffffffffffffL,"1.7976931348623157E+308")]
    [TestCase(-4503599627370497L,"-1.7976931348623157E+308")]
    [TestCase(0x7ff0000000000000L,"INF")]
    [TestCase(-4503599627370496L,"-INF")]
    public void Double_literal_wire_and_exact_bits(long bits, string text)
    {
        double value = BitConverter.Int64BitsToDouble(bits);
        CheckRoot(value, "Double", text, read => BitConverter.DoubleToInt64Bits(read).ShouldBe(bits));
    }

    [Test]
    public void NaN_uses_XML_spelling_without_promising_payload_or_sign()
    {
        CheckRoot(float.NaN, "Single", "NaN", read => float.IsNaN(read).ShouldBeTrue());
        CheckRoot(double.NaN, "Double", "NaN", read => double.IsNaN(read).ShouldBeTrue());
    }
    [TestCase(" \t\r\n+1.25e+2 \r\n",125)]
    [TestCase("-2.5E-1",-0.25)]
    public void Floating_exponents_and_XML_whitespace_have_independent_value_oracles(string text, double expected)
    {
        BitConverter.SingleToInt32Bits(Serializer.Deserialize<float>("<Single>" + text + "</Single>")).ShouldBe(BitConverter.SingleToInt32Bits((float)expected));
        BitConverter.DoubleToInt64Bits(Serializer.Deserialize<double>("<Double>" + text + "</Double>")).ShouldBe(BitConverter.DoubleToInt64Bits(expected));
    }
    [TestCase(0,0,0,false,0,"0")]
    [TestCase(12300,0,0,false,4,"1.2300")]
    [TestCase(12300,0,0,true,4,"-1.2300")]
    [TestCase(1,0,0,false,28,"0.0000000000000000000000000001")]
    [TestCase(-1,-1,-1,false,0,"79228162514264337593543950335")]
    [TestCase(-1,-1,-1,true,0,"-79228162514264337593543950335")]
    public void Decimal_preserves_scale_and_value(int low, int mid, int high, bool negative, byte scale, string text)
    {
        decimal value = new(low, mid, high, negative, scale);
        CheckRoot(value, "Decimal", text, read => decimal.GetBits(read).ShouldBe(decimal.GetBits(value)));
    }

    [Test]
    public void Decimal_ordinary_signed_input_preserves_trailing_zero_scale()
    {
        decimal read = Serializer.Deserialize<decimal>("<Decimal> \t+001.2300 \r\n</Decimal>");
        decimal.GetBits(read).ShouldBe(new[] { 12300, 0, 0, 4 << 16 });
        Serializer.Serialize(read).ShouldBe("<Decimal>1.2300</Decimal>");
    }

    private static Guid ExpectedGuid => new(0x00112233, 0x4455, 0x6677, 0x88, 0x99, 0xaa, 0xbb, 0xcc, 0xdd, 0xee, 0xff);
    private const string GuidText = "00112233-4455-6677-8899-aabbccddeeff";
    [TestCase(GuidText)]
    [TestCase("00112233445566778899AABBCCDDEEFF")]
    [TestCase("{00112233-4455-6677-8899-AABBCCDDEEFF}")]
    [TestCase("(00112233-4455-6677-8899-aabbccddeeff)")]
    public void Guid_ordinary_alternate_spellings_parse_to_independent_components(string text)
    {
        Serializer.Deserialize<Guid>("<Guid>" + text + "</Guid>").ShouldBe(ExpectedGuid);
        CheckRoot(ExpectedGuid, "Guid", GuidText, read => read.ShouldBe(ExpectedGuid));
    }

    [Test]
    public void Reflection_and_explicit_metadata_share_literal_attribute_and_element_values()
    {
        var value = new IndependentNoncalendarModel { Single = -1.5f, Double = double.NegativeInfinity,
            Decimal = 1.2300m, Guid = ExpectedGuid };
        const string wire = "<noncalendar s=\"-1.5\"><d>-INF</d><m>1.2300</m><g>" + GuidText + "</g></noncalendar>";
        Serializer.Serialize(value).ShouldBe(wire);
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
        Serializer.Serialize(value, options, info).ShouldBe(wire);
        CheckMembers(Serializer.Deserialize(wire, options, info)!);
    }

    private static void CheckMembers(IndependentNoncalendarModel read)
    {
        read.Single.ShouldBe(-1.5f);
        read.Double.ShouldBe(double.NegativeInfinity);
        decimal.GetBits(read.Decimal).ShouldBe(new[] { 12300, 0, 0, 4 << 16 });
        read.Guid.ShouldBe(ExpectedGuid);
    }

    [Test]
    public void Numeric_wire_and_parse_ignore_current_decimal_separator_and_sign()
    {
        var previous = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = culture;
            CheckRoot(-1.5f, "Single", "-1.5", read => read.ShouldBe(-1.5f));
            CheckRoot(-1.5d, "Double", "-1.5", read => read.ShouldBe(-1.5d));
            CheckRoot(-1.2300m, "Decimal", "-1.2300", read =>
                decimal.GetBits(read).ShouldBe(new[] { 12300, 0, 0, unchecked((int)0x80040000) }));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Test]
    public async Task Async_scalar_and_list_reads_use_the_same_literal_value_oracles()
    {
        await CheckAsync<float>("Single", "-0", read => BitConverter.SingleToInt32Bits(read).ShouldBe(int.MinValue));
        await CheckAsync<double>("Double", "5E-324", read => BitConverter.DoubleToInt64Bits(read).ShouldBe(1L));
        await CheckAsync<float>("Single", "INF", read => read.ShouldBe(float.PositiveInfinity));
        await CheckAsync<double>("Double", "-INF", read => read.ShouldBe(double.NegativeInfinity));
        await CheckAsync<float>("Single", "NaN", read => float.IsNaN(read).ShouldBeTrue());
        await CheckAsync<double>("Double", "NaN", read => double.IsNaN(read).ShouldBeTrue());
        await CheckAsync<decimal>("Decimal", "1.2300", read =>
            decimal.GetBits(read).ShouldBe(new[] { 12300, 0, 0, 4 << 16 }));
        await CheckAsync<Guid>("Guid", GuidText, read => read.ShouldBe(ExpectedGuid));
    }
    [TestCase("")]
    [TestCase("1,000")]
    [TestCase("1e")]
    public void Ordinary_malformed_numeric_text_throws_FormatException(string text)
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<float>("<Single>" + text + "</Single>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<double>("<Double>" + text + "</Double>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<decimal>("<Decimal>" + text + "</Decimal>"));
    }

    [Test]
    public void Decimal_exponent_and_overflow_and_invalid_Guid_retain_exception_categories()
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<decimal>("<Decimal>1e2</Decimal>"));
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Serializer.Deserialize<decimal>("<Decimal>79228162514264337593543950336</Decimal>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<Guid>("<Guid>not-a-guid</Guid>"));
    }

    private static void CheckRoot<T>(T value, string root, string text, Action<T> check) where T : struct
    {
        string wire = "<" + root + ">" + text + "</" + root + ">";
        Serializer.Serialize(value).ShouldBe(wire);
        Serializer.Serialize(value, typeof(T)).ShouldBe(wire);
        Serializer.SerializeToUtf8Bytes(value).ShouldBe(Encoding.UTF8.GetBytes(wire));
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
        count.ShouldBe(1);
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
