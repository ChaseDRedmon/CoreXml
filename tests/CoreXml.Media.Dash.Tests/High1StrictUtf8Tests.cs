using CoreXml.Media.Dash;
using Xunit;

namespace CoreXml.Media.Dash.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void DashMpdReader_UnpairedSurrogateAndInvalidUtf8_ThrowDashMalformedXml()
    {
        Assert.Equal("DASH_MALFORMED_XML", Assert.Throws<DashException>(() => DashMpdReader.Read("<MPD>bad\uD800</MPD>")).ErrorCode);
        Assert.Equal("DASH_MALFORMED_XML", Assert.Throws<DashException>(() => DashMpdReader.Read([.. "<MPD>"u8, 0xFF, .. "</MPD>"u8])).ErrorCode);
    }
}
