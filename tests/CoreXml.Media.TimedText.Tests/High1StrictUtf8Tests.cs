using CoreXml.Media.TimedText;
using Xunit;

namespace CoreXml.Media.TimedText.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void TimedTextReaders_UnpairedSurrogateAndInvalidUtf8_ThrowTtmlMalformedXml()
    {
        Assert.Equal("TTML_MALFORMED_XML", Assert.Throws<TtmlFormatException>(() => TtmlDocument.Parse("<tt>bad\uD800</tt>")).ErrorCode);
        Assert.Equal("TTML_MALFORMED_XML", Assert.Throws<TtmlFormatException>(() => TtmlDocument.Parse([.. "<tt>"u8, 0xFF, .. "</tt>"u8])).ErrorCode);
        Assert.Equal("TTML_MALFORMED_XML", Assert.Throws<TtmlFormatException>(() => SmpteTtReader.Read("<tt>bad\uDC00</tt>")).ErrorCode);
    }
}
