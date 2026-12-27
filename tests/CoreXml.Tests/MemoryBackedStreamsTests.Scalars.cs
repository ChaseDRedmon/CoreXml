using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class CalendarPacket
{
    [XmlAttribute("digest")]
    public XmlHexBinary Digest { get; set; }
    public XmlHexBinary Hex { get; set; }
    public byte[] Binary { get; set; } = [];
    public DateTimeOffset Stamp { get; set; }
    public DateOnly Day { get; set; }
    public TimeOnly Time { get; set; }
    public Uri? Address { get; set; }
    public uint Total { get; set; }
    public double Amount { get; set; }
}

[XmlSerializable(typeof(CalendarPacket))]
public sealed partial class CalendarPacketContext : XmlSerializerContext;

public sealed partial class MemoryBackedStreamsTests
{
    [Test]
    public async Task Scalar_profiles_agree_on_literal_input_and_preserve_byte_array_defaults()
    {
        const string wire = "<CalendarPacket digest=' 00aA '><Hex>\t00aaff \r\n</Hex><Binary>AKr/</Binary>" +
            "<Stamp>2024-12-31T24:00:00.000+05:30</Stamp><Day> \r\n2024-02-29\t</Day>" +
            "<Time> 24:00:00.000000000 \t</Time><Address> a  b </Address>" +
            "<Total>4294967295</Total><Amount>INF</Amount></CalendarPacket>";
        byte[] data = Encoding.UTF8.GetBytes(wire);
        var context = CalendarPacketContext.Default;
        var packet = Serializer.Deserialize<CalendarPacket>(wire);
        Check(packet);
        Check(Serializer.Deserialize<CalendarPacket>(wire, context));
        Check(Serializer.Deserialize<CalendarPacket>(data));
        Check(Serializer.Deserialize<CalendarPacket>(data, context));
        foreach (bool generated in new[] { false, true })
        {
            using var stream = new BoundedChunkRecordingStream(data, 1);
            Check(generated ? await Serializer.DeserializeAsync<CalendarPacket>(stream, context)
                            : await Serializer.DeserializeAsync<CalendarPacket>(stream));
            var reader = PipeReader.Create(BuildSegmentedSequence(data, [1], includeEmptySegments: true));
            try
            {
                Check(generated ? await Serializer.DeserializeAsync<CalendarPacket>(reader, context)
                                : await Serializer.DeserializeAsync<CalendarPacket>(reader));
            }
            finally { await reader.CompleteAsync(); }
        }

        string xml = Serializer.Serialize(packet, context);
        Serializer.Serialize(packet).ShouldBe(xml);
        Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(packet, context)).ShouldBe(xml);
        xml.ShouldContain("digest=\"00AA\"",Shouldly.Case.Sensitive);
        xml.ShouldContain("<Hex>00AAFF</Hex>",Shouldly.Case.Sensitive);
        xml.ShouldContain("<Binary>AKr/</Binary>",Shouldly.Case.Sensitive);
        Check(Serializer.Deserialize<CalendarPacket>(xml, context));

        static void Check(CalendarPacket? value)
        {
            value.ShouldNotBeNull();
            value.Digest.ToString().ShouldBe("00AA");
            value.Hex.Bytes.ToArray().ShouldBe(new byte[] { 0, 170, 255 });
            value.Binary.ShouldBe(new byte[] { 0, 170, 255 });
            new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(330)).EqualsExact(value.Stamp).ShouldBeTrue();
            value.Day.ShouldBe(new DateOnly(2024, 2, 29));
            value.Time.ShouldBe(TimeOnly.MinValue);
            (value.Address?.OriginalString).ShouldBe(" a  b ");
            value.Total.ShouldBe(uint.MaxValue);
            value.Amount.ShouldBe(double.PositiveInfinity);
        }
    }
    [TestCase("Hex","f")]
    [TestCase("Hex","12 34")]
    [TestCase("Hex","gg")]
    [TestCase("Hex","\u00A0AB\u00A0")]
    [TestCase("Day","2000-03-01Z")]
    [TestCase("Day","\u00A02000-03-01\u00A0")]
    [TestCase("Time","12:34:56-01:00")]
    [TestCase("Time","24:00:00.")]
    [TestCase("Time","24:00:00.000000001")]
    [TestCase("Time","24:00:01")]
    [TestCase("Total","+1")]
    [TestCase("Amount","+INF")]
    public async Task Invalid_scalar_lexemes_fail_in_all_routes(string name, string text)
    {
        string xml = $"<CalendarPacket><{name}>{text}</{name}></CalendarPacket>";
        byte[] data = Encoding.UTF8.GetBytes(xml);
        var context = CalendarPacketContext.Default;
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<CalendarPacket>(xml));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<CalendarPacket>(xml, context));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<CalendarPacket>(data));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<CalendarPacket>(data, context));
        foreach (bool generated in new[] { false, true })
        {
            var reader = PipeReader.Create(BuildSegmentedSequence(data, [1, 2], includeEmptySegments: true));
            try
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => generated
                    ? Serializer.DeserializeAsync<CalendarPacket>(reader, context).AsTask()
                    : Serializer.DeserializeAsync<CalendarPacket>(reader).AsTask());
            }
            finally { await reader.CompleteAsync(); }
        }
    }

    [Test]
    public void Hex_root_borrows_on_creation_and_decodes_into_independent_memory()
    {
        byte[] backing = [0, 255, 32, 0];
        XmlHexBinary value = new(backing.AsMemory(1, 2));
        value.Bytes.Equals(backing.AsMemory(1, 2)).ShouldBeTrue();
        var context = CalendarPacketContext.Default;
        var expected = new XmlHexBinary(new byte[] { 255, 32 });
        value.ShouldBe(expected);
        (expected == value).ShouldBeTrue();
        (expected != default).ShouldBeTrue();
        expected.GetHashCode().ShouldBe(value.GetHashCode());
        Serializer.Deserialize<XmlHexBinary>("<XmlHexBinary/>", context).ShouldBe(default);
        Serializer.Deserialize<XmlHexBinary>("<XmlHexBinary>  </XmlHexBinary>").ShouldBe(default);
        var data = Serializer.SerializeToUtf8Bytes(value, context);
        Encoding.UTF8.GetString(data).ShouldContain("<XmlHexBinary>FF20</XmlHexBinary>",Shouldly.Case.Sensitive);
        var result = Serializer.Deserialize<XmlHexBinary>(data, context);
        Array.Clear(data);
        result.ShouldBe(expected);
        result.Bytes.Equals(value.Bytes).ShouldBeFalse();
        Serializer.Deserialize<TimeOnly>("<TimeOnly>\t03:04:05.6 \r</TimeOnly>").ShouldBe(new TimeOnly(3, 4, 5, 600));
    }
    [TestCase("2024-02-29T24:00:00Z",true,0)]
    [TestCase("2024-02-29T24:00:00.000-03:30",true,-210)]
    [TestCase("2024-02-29T24:00:01Z",false,0)]
    [TestCase("2024-02-29T24:00:00.000000001Z",false,0)]
    [TestCase("9999-12-31T24:00:00Z",false,0)]
    public void Calendar_tokens_apply_rollover_before_offset_projection(string literal, bool valid, int minutes)
    {
        Check(literal);
        Check("\u00a0 " + literal + " \u2003");
        Check("&#160;" + literal + "&#x2003;");
        if (minutes == 0 && valid)
        {
            Check("2024-02-29T24:00:00." + new string('0', 150) + "Z");
            Check("2024-02-29T24:00:00." + new string('0', 150) + "&#90;");
        }
        void Check(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes($"<r>{text}</r>");
            foreach (bool split in new[] { false, true })
            {
                var reader = split
                    ? new Utf8XmlReader(BuildSegmentedSequence(data, [1], includeEmptySegments: true))
                    : new Utf8XmlReader(data);
                reader.Read().ShouldBeTrue();
                reader.Read().ShouldBeTrue();
                reader.TryGetDateTime(out var date).ShouldBe(valid);
                reader.TryGetDateTimeOffset(out var offset).ShouldBe(valid);
                if (!valid) continue;
                var expected = new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.FromMinutes(minutes));
                expected.EqualsExact(offset).ShouldBeTrue();
                date.ShouldBe(minutes == 0 ? expected.UtcDateTime : expected.LocalDateTime);
                date.Kind.ShouldBe(minutes == 0 ? DateTimeKind.Utc : DateTimeKind.Local);
            }
        }
    }
    [TestCase("+INF",false,0d)]
    [TestCase("INF",true,double.PositiveInfinity)]
    [TestCase("-INF",true,double.NegativeInfinity)]
    [TestCase("+1.25",true,1.25d)]
    public void Token_double_uses_the_serializer_infinity_profile(string literal, bool valid, double expected)
    {
        byte[] data = Encoding.UTF8.GetBytes($"<n> {literal} </n>");
        var reader = new Utf8XmlReader(BuildSegmentedSequence(data, [1], includeEmptySegments: true));
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        reader.TryGetDouble(out var number).ShouldBe(valid);
        if (valid) number.ShouldBe(expected);
    }
}
