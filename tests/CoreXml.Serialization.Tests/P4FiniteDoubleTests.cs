using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P4FiniteDoubleTests
{
    private static double NegativeZero => BitConverter.Int64BitsToDouble(long.MinValue);

    [Test]
    public void Nullable_negative_zero_has_exact_literal_and_bits()
    {
        const string expected = "<Double>-0</Double>";
        double? value = NegativeZero;
        S.Serialize(value).ShouldBe(expected);
        S.SerializeToUtf8Bytes(value).ShouldBe(Encoding.UTF8.GetBytes(expected));
        BitConverter.DoubleToInt64Bits(S.Deserialize<double?>(expected)!.Value).ShouldBe(long.MinValue);
        const string nil = "<Double xsi:nil=\"true\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" />";
        S.Serialize<double?>(null).ShouldBe(nil);
        S.Deserialize<double?>(nil).ShouldBeNull();
    }

    [Test]
    public void Exact_declared_converter_precedes_finite_double_dispatch_without_nullable_adaptation()
    {
        var number = new NumberConverter();
        var optional = new NullableNumberConverter();
        var plainOptions = new XmlSerializerOptions(); plainOptions.Converters.Add(number);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(NegativeZero, plainOptions)).ShouldBe("<Double>number</Double>");
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes<double?>(NegativeZero, plainOptions)).ShouldBe("<Double>-0</Double>");
        number.Writes.ShouldBe(1);
        var bothOptions = new XmlSerializerOptions(); bothOptions.Converters.Add(number); bothOptions.Converters.Add(optional);
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes<double?>(NegativeZero, bothOptions)).ShouldBe("<Double>optional</Double>");
        Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(NegativeZero, bothOptions)).ShouldBe("<Double>number</Double>");
        ((number.Writes, optional.Writes)).ShouldBe((2, 1));
    }
    [TestCase(false,false)] [TestCase(false,true)]
    [TestCase(true,false)] [TestCase(true,true)]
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
            void Check(P4FiniteDoubleModel value) => NUnit.Framework.Assert.That(value.Calls, Is.EqualTo(new[] { "Value", "Maybe", "Values" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var owned = NewValue(); S.SerializeToUtf8Bytes(owned, options).ShouldBe(Encoding.UTF8.GetBytes(expected)); Check(owned);
            var text = NewValue(); S.Serialize(text, options).ShouldBe(expected); Check(text);
            var borrowed = NewValue(); using var stream = new MemoryStream();
            S.Serialize(stream, borrowed, options); stream.CanWrite.ShouldBeTrue(); Encoding.UTF8.GetString(stream.ToArray()).ShouldBe(expected); Check(borrowed);
            var read = S.Deserialize<P4FiniteDoubleModel>(expected, options)!;
            read.Value.ShouldBe(1.5); BitConverter.DoubleToInt64Bits(read.Maybe!.Value).ShouldBe(long.MinValue);
            read.Values.Select(BitConverter.DoubleToInt64Bits).ShouldBe(new[] { 1L, BitConverter.DoubleToInt64Bits(double.MinValue) });
        }
        finally { CultureInfo.CurrentCulture = oldCulture; }
    }

    [Test]
    public void Ordinary_borrowed_numeric_output_preserves_primary_sink_failure_and_ownership()
    {
        using var output = new FailedOutput();
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => S.Serialize(output, 1.5d)).ShouldBeSameAs(output.Primary);
        Encoding.UTF8.GetString(output.ToArray()).ShouldBe("<Double>");
        output.FailedWrites.ShouldBe(1);
        output.Flushes.ShouldBe(0);
        output.CanWrite.ShouldBeTrue();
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
