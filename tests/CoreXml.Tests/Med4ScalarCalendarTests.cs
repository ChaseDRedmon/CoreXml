using System.Text;
using Xunit;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class Med4ScalarCalendarTests
{
    [Theory]
    [InlineData("2024-02-29T12:34:56+00:60")]
    [InlineData("2024-02-29T12:34:56-00:60")]
    [InlineData("2024-02-29T12:34:56+01:60")]
    [InlineData("2024-02-29T12:34:56-01:60")]
    [InlineData("2024-02-29T12:34:56+12:99")]
    [InlineData("2024-02-29T12:34:56-12:99")]
    [InlineData("2024-02-29T12:34:56+14:60")]
    [InlineData("12:34:56+01:60")]
    public async Task Issue1317_InvalidTimezoneMinutes_ThrowFormatExceptionOnDateTimeAndDateTimeOffset(string lexical)
    {
        const string expected = "The XML value is not a valid AllXsd value.";

        string dtXml = "<DateTime>" + lexical + "</DateTime>";
        string dtoXml = "<DateTimeOffset>" + lexical + "</DateTimeOffset>";

        FormatException dtEx = Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTime>(dtXml));
        Assert.Equal(expected, dtEx.Message);
        Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTime>(Encoding.UTF8.GetBytes(dtXml)));
        using (var dtStream = new MemoryStream(Encoding.UTF8.GetBytes(dtXml)))
        {
            FormatException asyncDtEx = await Assert.ThrowsAsync<FormatException>(() => Serializer.DeserializeAsync<DateTime>(dtStream).AsTask());
            Assert.Equal(expected, asyncDtEx.Message);
        }

        FormatException dtoEx = Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTimeOffset>(dtoXml));
        Assert.Equal(expected, dtoEx.Message);
        Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTimeOffset>(Encoding.UTF8.GetBytes(dtoXml)));
        using (var dtoStream = new MemoryStream(Encoding.UTF8.GetBytes(dtoXml)))
        {
            FormatException asyncDtoEx = await Assert.ThrowsAsync<FormatException>(() => Serializer.DeserializeAsync<DateTimeOffset>(dtoStream).AsTask());
            Assert.Equal(expected, asyncDtoEx.Message);
        }
    }

    [Theory]
    [InlineData("2024-02-29T12:34:56+14:01")]
    [InlineData("2024-02-29T12:34:56-14:01")]
    [InlineData("2024-02-29T12:34:56+15:00")]
    [InlineData("2024-02-29T12:34:56-15:00")]
    [InlineData("2024-02-29T12:34:56+99:00")]
    [InlineData("2024-02-29T12:34:56-99:00")]
    public async Task Issue1317_OutOfRangeTimezoneOffset_ThrowsFormatExceptionOnDateTime(string lexical)
    {
        const string expected = "The XML value is not a valid AllXsd value.";
        string dtXml = "<DateTime>" + lexical + "</DateTime>";

        FormatException dtEx = Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTime>(dtXml));
        Assert.Equal(expected, dtEx.Message);
        Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTime>(Encoding.UTF8.GetBytes(dtXml)));
        using var dtStream = new MemoryStream(Encoding.UTF8.GetBytes(dtXml));
        FormatException asyncDtEx = await Assert.ThrowsAsync<FormatException>(() => Serializer.DeserializeAsync<DateTime>(dtStream).AsTask());
        Assert.Equal(expected, asyncDtEx.Message);
    }

    [Theory]
    [InlineData("2024-02-29T12:34:56+14:00", 840)]
    [InlineData("2024-02-29T12:34:56-14:00", -840)]
    [InlineData("2024-02-29T12:34:56+00:59", 59)]
    [InlineData("2024-02-29T12:34:56-00:59", -59)]
    public void Issue1317_ValidBoundaryTimezoneOffsets_StillParseOnDateTimeAndDateTimeOffset(string lexical, int expectedOffsetMinutes)
    {
        DateTime dt = Serializer.Deserialize<DateTime>("<DateTime>" + lexical + "</DateTime>");
        Assert.Equal(DateTimeKind.Local, dt.Kind);

        DateTimeOffset dto = Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + lexical + "</DateTimeOffset>");
        Assert.Equal(TimeSpan.FromMinutes(expectedOffsetMinutes), dto.Offset);
    }
}
