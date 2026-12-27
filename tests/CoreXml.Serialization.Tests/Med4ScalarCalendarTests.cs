using System.Text;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Med4ScalarCalendarTests
{
    [TestCase("2024-02-29T12:34:56+00:60")]
    [TestCase("2024-02-29T12:34:56-00:60")]
    [TestCase("2024-02-29T12:34:56+01:60")]
    [TestCase("2024-02-29T12:34:56-01:60")]
    [TestCase("2024-02-29T12:34:56+12:99")]
    [TestCase("2024-02-29T12:34:56-12:99")]
    [TestCase("2024-02-29T12:34:56+14:60")]
    [TestCase("12:34:56+01:60")]
    public async Task Issue1317_InvalidTimezoneMinutes_ThrowFormatExceptionOnDateTimeAndDateTimeOffset(string lexical)
    {
        const string expected = "The XML value is not a valid AllXsd value.";

        string dtXml = "<DateTime>" + lexical + "</DateTime>";
        string dtoXml = "<DateTimeOffset>" + lexical + "</DateTimeOffset>";

        FormatException dtEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTime>(dtXml));
        dtEx.Message.ShouldBe(expected);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTime>(Encoding.UTF8.GetBytes(dtXml)));
        using (var dtStream = new MemoryStream(Encoding.UTF8.GetBytes(dtXml)))
        {
            FormatException asyncDtEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Serializer.DeserializeAsync<DateTime>(dtStream).AsTask());
            asyncDtEx.Message.ShouldBe(expected);
        }

        FormatException dtoEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTimeOffset>(dtoXml));
        dtoEx.Message.ShouldBe(expected);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTimeOffset>(Encoding.UTF8.GetBytes(dtoXml)));
        using (var dtoStream = new MemoryStream(Encoding.UTF8.GetBytes(dtoXml)))
        {
            FormatException asyncDtoEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Serializer.DeserializeAsync<DateTimeOffset>(dtoStream).AsTask());
            asyncDtoEx.Message.ShouldBe(expected);
        }
    }
    [TestCase("2024-02-29T12:34:56+14:01")]
    [TestCase("2024-02-29T12:34:56-14:01")]
    [TestCase("2024-02-29T12:34:56+15:00")]
    [TestCase("2024-02-29T12:34:56-15:00")]
    [TestCase("2024-02-29T12:34:56+99:00")]
    [TestCase("2024-02-29T12:34:56-99:00")]
    public async Task Issue1317_OutOfRangeTimezoneOffset_ThrowsFormatExceptionOnDateTime(string lexical)
    {
        const string expected = "The XML value is not a valid AllXsd value.";
        string dtXml = "<DateTime>" + lexical + "</DateTime>";

        FormatException dtEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTime>(dtXml));
        dtEx.Message.ShouldBe(expected);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTime>(Encoding.UTF8.GetBytes(dtXml)));
        using var dtStream = new MemoryStream(Encoding.UTF8.GetBytes(dtXml));
        FormatException asyncDtEx = await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => Serializer.DeserializeAsync<DateTime>(dtStream).AsTask());
        asyncDtEx.Message.ShouldBe(expected);
    }
    [TestCase("2024-02-29T12:34:56+14:00",840)]
    [TestCase("2024-02-29T12:34:56-14:00",-840)]
    [TestCase("2024-02-29T12:34:56+00:59",59)]
    [TestCase("2024-02-29T12:34:56-00:59",-59)]
    public void Issue1317_ValidBoundaryTimezoneOffsets_StillParseOnDateTimeAndDateTimeOffset(string lexical, int expectedOffsetMinutes)
    {
        DateTime dt = Serializer.Deserialize<DateTime>("<DateTime>" + lexical + "</DateTime>");
        dt.Kind.ShouldBe(DateTimeKind.Local);

        DateTimeOffset dto = Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + lexical + "</DateTimeOffset>");
        dto.Offset.ShouldBe(TimeSpan.FromMinutes(expectedOffsetMinutes));
    }
}
