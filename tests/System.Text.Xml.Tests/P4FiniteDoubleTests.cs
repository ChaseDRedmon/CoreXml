using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class P4FiniteDoubleTests
{
    private static double NegativeZero => BitConverter.Int64BitsToDouble(long.MinValue);

    [Fact]
    public void Nullable_negative_zero_has_exact_literal_and_bits()
    {
        const string expected = "<Double>-0</Double>";
        double? value = NegativeZero;
        Assert.Equal(expected, S.Serialize(value));
        Assert.Equal(Encoding.UTF8.GetBytes(expected), S.SerializeToUtf8Bytes(value));
        Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(S.Deserialize<double?>(expected)!.Value));
        const string nil = "<Double xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
        Assert.Equal(nil, S.Serialize<double?>(null));
        Assert.Null(S.Deserialize<double?>(nil));
    }

    [Fact]
    public void Exact_declared_converter_precedes_finite_double_dispatch_without_nullable_adaptation()
    {
        var number = new NumberConverter();
        var optional = new NullableNumberConverter();
        var plainOptions = new XmlSerializerOptions(); plainOptions.Converters.Add(number);
        Assert.Equal("<Double>number</Double>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(NegativeZero, plainOptions)));
        Assert.Equal("<Double>-0</Double>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes<double?>(NegativeZero, plainOptions)));
        Assert.Equal(1, number.Writes);
        var bothOptions = new XmlSerializerOptions(); bothOptions.Converters.Add(number); bothOptions.Converters.Add(optional);
        Assert.Equal("<Double>optional</Double>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes<double?>(NegativeZero, bothOptions)));
        Assert.Equal("<Double>number</Double>", Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(NegativeZero, bothOptions)));
        Assert.Equal((2, 1), (number.Writes, optional.Writes));
    }

    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public void Finite_members_and_collection_preserve_literal_carriers_and_getter_counts(bool generated, bool indented)
    {
        var oldCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var options = new XmlSerializerOptions { WriteIndented = indented, NewLine = "\n" };
            if (generated) _ = new P4FiniteDoubleContext(options);
            string expected = indented
                ? "<numbers>\n  <value>1.5</value>\n  <maybe>-0</maybe>\n  <values>\n    <Item>5E-324</Item>\n    <Item>-1.7976931348623157E+308</Item>\n  </values>\n</numbers>"
                : "<numbers><value>1.5</value><maybe>-0</maybe><values><Item>5E-324</Item><Item>-1.7976931348623157E+308</Item></values></numbers>";
            P4FiniteDoubleModel NewValue() => new() { Value = 1.5, Maybe = NegativeZero, Values = [double.Epsilon, double.MinValue] };
            void Check(P4FiniteDoubleModel value) => Assert.Equal(new[] { "Value", "Maybe", "Values" }, value.Calls, StringComparer.Ordinal);
            var owned = NewValue(); Assert.Equal(Encoding.UTF8.GetBytes(expected), S.SerializeToUtf8Bytes(owned, options)); Check(owned);
            var text = NewValue(); Assert.Equal(expected, S.Serialize(text, options)); Check(text);
            var borrowed = NewValue(); using var stream = new MemoryStream();
            S.Serialize(stream, borrowed, options); Assert.True(stream.CanWrite); Assert.Equal(expected, Encoding.UTF8.GetString(stream.ToArray())); Check(borrowed);
            var read = S.Deserialize<P4FiniteDoubleModel>(expected, options)!;
            Assert.Equal(1.5, read.Value); Assert.Equal(long.MinValue, BitConverter.DoubleToInt64Bits(read.Maybe!.Value));
            Assert.Equal(new[] { 1L, BitConverter.DoubleToInt64Bits(double.MinValue) }, read.Values.Select(BitConverter.DoubleToInt64Bits));
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    [Fact]
    public void Ordinary_borrowed_numeric_output_preserves_primary_sink_failure_and_ownership()
    {
        using var output = new FailedOutput();
        Assert.Same(output.Primary, Assert.Throws<IOException>(() => S.Serialize(output, 1.5d)));
        Assert.Equal("<Double>", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(1, output.FailedWrites);
        Assert.Equal(0, output.Flushes);
        Assert.True(output.CanWrite);
    }

    private sealed class NumberConverter : XmlConverter<double>
    {
        internal int Writes;
        public override double Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, double value, XmlSerializerOptions options) { Writes++; writer.WriteString("number"); }
    }
    private sealed class NullableNumberConverter : XmlConverter<double?>
    {
        internal int Writes;
        public override double? Read(CoreXmlReader reader, XmlSerializerOptions options) => throw new NotSupportedException();
        public override void Write(CoreXmlWriter writer, double? value, XmlSerializerOptions options) { Writes++; writer.WriteString("optional"); }
    }
    private sealed class FailedOutput : MemoryStream
    {
        internal readonly IOException Primary = new("numeric output");
        internal int FailedWrites, Flushes;
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            // Fail the ordinary numeric content write, not initial element markup.
            if (FailedWrites != 0 || buffer.Contains((byte)'1')) { FailedWrites++; throw Primary; }
            base.Write(buffer.ToArray(), 0, buffer.Length);
        }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() => Flushes++;
    }
}

[XmlRoot("numbers")]
public sealed class P4FiniteDoubleModel
{
    internal readonly List<string> Calls = [];
    private double _value;
    private double? _maybe;
    private List<double> _values = [];
    [XmlElement("value"), XmlPropertyOrder(1)] public double Value { get { Calls.Add("Value"); return _value; } set => _value = value; }
    [XmlElement("maybe"), XmlPropertyOrder(2)] public double? Maybe { get { Calls.Add("Maybe"); return _maybe; } set => _maybe = value; }
    [XmlElement("values"), XmlPropertyOrder(3)] public List<double> Values { get { Calls.Add("Values"); return _values; } set => _values = value; }
}

[XmlSourceGenerationOptions(GenerationMode = XmlSourceGenerationMode.Metadata)]
[XmlSerializable(typeof(P4FiniteDoubleModel))]
public partial class P4FiniteDoubleContext : XmlSerializerContext;
