using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

public sealed class XmlScalarXsdDateTimeTests
{
    [TestCase("2026-06-15T12:30:45",2026,6,15,12,30,45,0,0)]
    [TestCase(" \t\r\n2026-06-15T12:30:45Z \t\r\n",2026,6,15,12,30,45,0,0)]
    [TestCase("2026-06-15T12:30:45+02:30",2026,6,15,12,30,45,0,150)]
    [TestCase("2026-06-15T12:30:45-14:00",2026,6,15,12,30,45,0,-840)]
    [TestCase("2026-06-15T12:30:45+14:00",2026,6,15,12,30,45,0,840)]
    [TestCase("2026-06-15T12:30:45.123456789Z",2026,6,15,12,30,45,1234567,0)]
    [TestCase("2026-06-15T24:00:00Z",2026,6,16,0,0,0,0,0)]
    [TestCase("2026-06-15T24:00:00.00000000Z",2026,6,16,0,0,0,0,0)]
    [TestCase("2026-06-15T24:00:00+02:00",2026,6,16,0,0,0,0,120)]
    public void TryParseXsdDateTime_AcceptsValidValuesAndTruncatesSubTicks(
        string input, int y, int m, int d, int h, int min, int s, long ticks, int offsetMinutes)
    {
        var expected = new DateTimeOffset(y, m, d, h, min, s, TimeSpan.FromMinutes(offsetMinutes)).AddTicks(ticks);

        XmlScalar.TryParseXsdDateTime(input.AsSpan(), out DateTimeOffset charVal).ShouldBeTrue();
        charVal.ShouldBe(expected);
        charVal.Offset.ShouldBe(expected.Offset);

        XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(input), out DateTimeOffset utf8Val).ShouldBeTrue();
        utf8Val.ShouldBe(expected);
        utf8Val.Offset.ShouldBe(expected.Offset);
    }
    [TestCase("")]
    [TestCase("2026-06-15")]
    [TestCase("12:30:45")]
    [TestCase("12:30:45Z")]
    [TestCase("--06-15")]
    [TestCase("0000-06-15T12:30:45Z")]
    [TestCase("2026-06-15t12:30:45Z")]
    [TestCase("2026-06-15T12:30:45z")]
    [TestCase("2026-06-15T12:30:45.")]
    [TestCase("2026-06-15T12:30:45.Z")]
    [TestCase("2026-06-15T24:00:00.00000001Z")]
    [TestCase("2026-06-15T24:00:01Z")]
    [TestCase("2026-06-15T24:01:00Z")]
    [TestCase("9999-12-31T24:00:00Z")]
    [TestCase("9999-12-31T23:59:59-01:00")]
    [TestCase("0001-01-01T00:00:00+01:00")]
    [TestCase("2026-06-15T12:30:45+14:01")]
    [TestCase("2026-06-15T12:30:45-15:00")]
    [TestCase("2026-06-15T12:30:45+01:60")]
    [TestCase("\u00A02026-06-15T12:30:45Z")]
    [TestCase("2026-06-15T12:30:45Z\u00A0")]
    [TestCase("2026-02-29T12:30:45Z")]
    public void TryParseXsdDateTime_RejectsInvalidValues(string input)
    {
        XmlScalar.TryParseXsdDateTime(input.AsSpan(), out _).ShouldBeFalse();
        XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(input), out _).ShouldBeFalse();
    }

    [Test]
    public void TryParseXsdDateTime_EnforcesTimezoneAndUtcZFlags()
    {
        const string unzoned = "2026-06-15T12:30:45";
        const string offset = "2026-06-15T12:30:45+02:00";
        const string utcZ = "2026-06-15T12:30:45Z";

        XmlScalar.TryParseXsdDateTime(unzoned.AsSpan(), out _, requireTimezone: false, requireUtcZ: false).ShouldBeTrue();
        XmlScalar.TryParseXsdDateTime(unzoned.AsSpan(), out _, requireTimezone: true, requireUtcZ: false).ShouldBeFalse();
        XmlScalar.TryParseXsdDateTime(unzoned.AsSpan(), out _, requireTimezone: false, requireUtcZ: true).ShouldBeFalse();

        XmlScalar.TryParseXsdDateTime(offset.AsSpan(), out _, requireTimezone: true, requireUtcZ: false).ShouldBeTrue();
        XmlScalar.TryParseXsdDateTime(offset.AsSpan(), out _, requireTimezone: false, requireUtcZ: true).ShouldBeFalse();
        XmlScalar.TryParseXsdDateTime(offset.AsSpan(), out _, requireTimezone: true, requireUtcZ: true).ShouldBeFalse();

        XmlScalar.TryParseXsdDateTime(utcZ.AsSpan(), out _, requireTimezone: true, requireUtcZ: true).ShouldBeTrue();
        XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(offset), out _, requireUtcZ: true).ShouldBeFalse();
        XmlScalar.TryParseXsdDateTime(Encoding.UTF8.GetBytes(utcZ), out _, requireUtcZ: true).ShouldBeTrue();
    }
}
