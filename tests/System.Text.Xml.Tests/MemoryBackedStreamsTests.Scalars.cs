using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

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
    [Fact]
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
        Assert.Equal(xml, Serializer.Serialize(packet));
        Assert.Equal(xml, Encoding.UTF8.GetString(Serializer.SerializeToUtf8Bytes(packet, context)));
        Assert.Contains("digest=\"00AA\"", xml, StringComparison.Ordinal);
        Assert.Contains("<Hex>00AAFF</Hex>", xml, StringComparison.Ordinal);
        Assert.Contains("<Binary>AKr/</Binary>", xml, StringComparison.Ordinal);
        Check(Serializer.Deserialize<CalendarPacket>(xml, context));

        static void Check(CalendarPacket? value)
        {
            Assert.NotNull(value);
            Assert.Equal("00AA", value.Digest.ToString());
            Assert.Equal(new byte[] { 0, 170, 255 }, value.Hex.Bytes.ToArray());
            Assert.Equal(new byte[] { 0, 170, 255 }, value.Binary);
            Assert.True(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(330)).EqualsExact(value.Stamp));
            Assert.Equal(new DateOnly(2024, 2, 29), value.Day);
            Assert.Equal(TimeOnly.MinValue, value.Time);
            Assert.Equal(" a  b ", value.Address?.OriginalString);
            Assert.Equal(uint.MaxValue, value.Total);
            Assert.Equal(double.PositiveInfinity, value.Amount);
        }
    }

    [Theory]
    [InlineData("Hex", "f")]
    [InlineData("Hex", "12 34")]
    [InlineData("Hex", "gg")]
    [InlineData("Hex", "\u00A0AB\u00A0")]
    [InlineData("Day", "2000-03-01Z")]
    [InlineData("Day", "\u00A02000-03-01\u00A0")]
    [InlineData("Time", "12:34:56-01:00")]
    [InlineData("Time", "24:00:00.")]
    [InlineData("Time", "24:00:00.000000001")]
    [InlineData("Time", "24:00:01")]
    [InlineData("Total", "+1")]
    [InlineData("Amount", "+INF")]
    public async Task Invalid_scalar_lexemes_fail_in_all_routes(string name, string text)
    {
        string xml = $"<CalendarPacket><{name}>{text}</{name}></CalendarPacket>";
        byte[] data = Encoding.UTF8.GetBytes(xml);
        var context = CalendarPacketContext.Default;
        Assert.Throws<FormatException>(() => Serializer.Deserialize<CalendarPacket>(xml));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<CalendarPacket>(xml, context));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<CalendarPacket>(data));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<CalendarPacket>(data, context));
        foreach (bool generated in new[] { false, true })
        {
            var reader = PipeReader.Create(BuildSegmentedSequence(data, [1, 2], includeEmptySegments: true));
            try
            {
                await Assert.ThrowsAsync<FormatException>(() => generated
                    ? Serializer.DeserializeAsync<CalendarPacket>(reader, context).AsTask()
                    : Serializer.DeserializeAsync<CalendarPacket>(reader).AsTask());
            }
            finally { await reader.CompleteAsync(); }
        }
    }

    [Fact]
    public void Hex_root_borrows_on_creation_and_decodes_into_independent_memory()
    {
        byte[] backing = [0, 255, 32, 0];
        XmlHexBinary value = new(backing.AsMemory(1, 2));
        Assert.True(value.Bytes.Equals(backing.AsMemory(1, 2)));
        var context = CalendarPacketContext.Default;
        var expected = new XmlHexBinary(new byte[] { 255, 32 });
        Assert.Equal(expected, value);
        Assert.True(expected == value);
        Assert.True(expected != default);
        Assert.Equal(value.GetHashCode(), expected.GetHashCode());
        Assert.Equal(default, Serializer.Deserialize<XmlHexBinary>("<XmlHexBinary/>", context));
        Assert.Equal(default, Serializer.Deserialize<XmlHexBinary>("<XmlHexBinary>  </XmlHexBinary>"));
        var data = Serializer.SerializeToUtf8Bytes(value, context);
        Assert.Contains("<XmlHexBinary>FF20</XmlHexBinary>", Encoding.UTF8.GetString(data), StringComparison.Ordinal);
        var result = Serializer.Deserialize<XmlHexBinary>(data, context);
        Array.Clear(data);
        Assert.Equal(expected, result);
        Assert.False(result.Bytes.Equals(value.Bytes));
        Assert.Equal(new TimeOnly(3, 4, 5, 600), Serializer.Deserialize<TimeOnly>("<TimeOnly>\t03:04:05.6 \r</TimeOnly>"));
    }

    [Theory]
    [InlineData("2024-02-29T24:00:00Z", true, 0)]
    [InlineData("2024-02-29T24:00:00.000-03:30", true, -210)]
    [InlineData("2024-02-29T24:00:01Z", false, 0)]
    [InlineData("2024-02-29T24:00:00.000000001Z", false, 0)]
    [InlineData("9999-12-31T24:00:00Z", false, 0)]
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
                Assert.True(reader.Read());
                Assert.True(reader.Read());
                Assert.Equal(valid, reader.TryGetDateTime(out var date));
                Assert.Equal(valid, reader.TryGetDateTimeOffset(out var offset));
                if (!valid) continue;
                var expected = new DateTimeOffset(2024, 3, 1, 0, 0, 0, TimeSpan.FromMinutes(minutes));
                Assert.True(expected.EqualsExact(offset));
                Assert.Equal(minutes == 0 ? expected.UtcDateTime : expected.LocalDateTime, date);
                Assert.Equal(minutes == 0 ? DateTimeKind.Utc : DateTimeKind.Local, date.Kind);
            }
        }
    }

    [Theory]
    [InlineData("+INF", false, 0d)]
    [InlineData("INF", true, double.PositiveInfinity)]
    [InlineData("-INF", true, double.NegativeInfinity)]
    [InlineData("+1.25", true, 1.25d)]
    public void Token_double_uses_the_serializer_infinity_profile(string literal, bool valid, double expected)
    {
        byte[] data = Encoding.UTF8.GetBytes($"<n> {literal} </n>");
        var reader = new Utf8XmlReader(BuildSegmentedSequence(data, [1], includeEmptySegments: true));
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        Assert.Equal(valid, reader.TryGetDouble(out var number));
        if (valid) Assert.Equal(expected, number);
    }
}
