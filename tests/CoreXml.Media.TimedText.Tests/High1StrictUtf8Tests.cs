using CoreXml.Media.TimedText;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.TimedText.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void TimedTextReaders_UnpairedSurrogateAndInvalidUtf8_ThrowTtmlMalformedXml()
    {
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlDocument.Parse("<tt>bad\uD800</tt>")).ErrorCode.ShouldBe("TTML_MALFORMED_XML");
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => TtmlDocument.Parse([.. "<tt>"u8, 0xFF, .. "</tt>"u8])).ErrorCode.ShouldBe("TTML_MALFORMED_XML");
        ShouldlyTestExtensions.ShouldThrowExact<TtmlFormatException>(() => SmpteTtReader.Read("<tt>bad\uDC00</tt>")).ErrorCode.ShouldBe("TTML_MALFORMED_XML");
    }
}
