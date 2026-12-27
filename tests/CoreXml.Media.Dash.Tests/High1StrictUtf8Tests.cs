using CoreXml.Media.Dash;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.Dash.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void DashMpdReader_UnpairedSurrogateAndInvalidUtf8_ThrowDashMalformedXml()
    {
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read("<MPD>bad\uD800</MPD>")).ErrorCode.ShouldBe("DASH_MALFORMED_XML");
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() => DashMpdReader.Read([.. "<MPD>"u8, 0xFF, .. "</MPD>"u8])).ErrorCode.ShouldBe("DASH_MALFORMED_XML");
    }
}
