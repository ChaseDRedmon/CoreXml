using System.Text;
using Xunit;

namespace CoreXml.Tests;

public sealed class XmlScalarXsdDateTimeTests
{
    [Theory]
    [InlineData("2026-06-15T12:30:45", 2026, 6, 15, 12, 30, 45, 0, 0)]
    [InlineData(" \t\r\n2026-06-15T12:30:45Z \t\r\n", 2026, 6, 15, 12, 30, 45, 0, 0)]
    [InlineData("2026-06-15T12:30:45+02:30", 2026, 6, 15, 12, 30, 45, 0, 150)]
    [InlineData("2026-06-15T12:30:45-14:00", 2026, 6, 15, 12, 30, 45, 0, -840)]
    [InlineData("2026-06-15T12:30:45+14:00", 2026, 6, 15, 12, 30, 45, 0, 840)]
    [InlineData("2026-06-15T12:30:45.123456789Z", 2026, 6, 15, 12, 30, 45, 1234567, 0)]
    [InlineData("2026-06-15T24:00:00Z", 2026, 6, 16, 0, 0, 0, 0, 0)]
    [InlineData("2026-06-15T24:00:00.00000000Z", 2026, 6, 16, 0, 0, 0, 0, 0)]
    [InlineData("2026-06-15T24:00:00+02:00", 2026, 6, 16, 0, 0, 0, 0, 120)]
    public void TryParseXsdDateTime_AcceptsValidValuesAndTruncatesSubTicks(
        string input, int y, int m, int d, int h, int min, int s, long ticks, int offsetMinutes)
    {
        var expected = new DateTimeOffset(y, m, d, h, min, s, TimeSpan.FromMinutes(offsetMinutes)).AddTicks(ticks);

        Assert.True(XmlScalar.TryParseXsdDateTime(input.AsSpan(), out DateTimeOffset charVal));
        Assert.Equal(expected, charVal);
        Assert.Equal(expected.Offset, charVal.Offset);

        Assert.True(XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(input), out DateTimeOffset utf8Val));
        Assert.Equal(expected, utf8Val);
        Assert.Equal(expected.Offset, utf8Val.Offset);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-06-15")]
    [InlineData("12:30:45")]
    [InlineData("12:30:45Z")]
    [InlineData("--06-15")]
    [InlineData("0000-06-15T12:30:45Z")]
    [InlineData("2026-06-15t12:30:45Z")]
    [InlineData("2026-06-15T12:30:45z")]
    [InlineData("2026-06-15T12:30:45.")]
    [InlineData("2026-06-15T12:30:45.Z")]
    [InlineData("2026-06-15T24:00:00.00000001Z")]
    [InlineData("2026-06-15T24:00:01Z")]
    [InlineData("2026-06-15T24:01:00Z")]
    [InlineData("9999-12-31T24:00:00Z")]
    [InlineData("9999-12-31T23:59:59-01:00")]
    [InlineData("0001-01-01T00:00:00+01:00")]
    [InlineData("2026-06-15T12:30:45+14:01")]
    [InlineData("2026-06-15T12:30:45-15:00")]
    [InlineData("2026-06-15T12:30:45+01:60")]
    [InlineData("\u00A02026-06-15T12:30:45Z")]
    [InlineData("2026-06-15T12:30:45Z\u00A0")]
    [InlineData("2026-02-29T12:30:45Z")]
    public void TryParseXsdDateTime_RejectsInvalidValues(string input)
    {
        Assert.False(XmlScalar.TryParseXsdDateTime(input.AsSpan(), out _));
        Assert.False(XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(input), out _));
    }

    [Fact]
    public void TryParseXsdDateTime_EnforcesTimezoneAndUtcZFlags()
    {
        const string unzoned = "2026-06-15T12:30:45";
        const string offset = "2026-06-15T12:30:45+02:00";
        const string utcZ = "2026-06-15T12:30:45Z";

        Assert.True(XmlScalar.TryParseXsdDateTime(unzoned.AsSpan(), out _, requireTimezone: false, requireUtcZ: false));
        Assert.False(XmlScalar.TryParseXsdDateTime(unzoned.AsSpan(), out _, requireTimezone: true, requireUtcZ: false));
        Assert.False(XmlScalar.TryParseXsdDateTime(unzoned.AsSpan(), out _, requireTimezone: false, requireUtcZ: true));

        Assert.True(XmlScalar.TryParseXsdDateTime(offset.AsSpan(), out _, requireTimezone: true, requireUtcZ: false));
        Assert.False(XmlScalar.TryParseXsdDateTime(offset.AsSpan(), out _, requireTimezone: false, requireUtcZ: true));
        Assert.False(XmlScalar.TryParseXsdDateTime(offset.AsSpan(), out _, requireTimezone: true, requireUtcZ: true));

        Assert.True(XmlScalar.TryParseXsdDateTime(utcZ.AsSpan(), out _, requireTimezone: true, requireUtcZ: true));
        Assert.False(XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(offset), out _, requireUtcZ: true));
        Assert.True(XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(utcZ), out _, requireUtcZ: true));
    }
}
