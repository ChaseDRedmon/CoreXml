using CoreXml.Media.Broadcast;
using Xunit;

namespace CoreXml.Media.Broadcast.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void BroadcastCodecs_UnpairedSurrogateAndInvalidUtf8_ThrowBroadcastException()
    {
        Assert.Equal("BXF_MALFORMED_XML", Assert.Throws<BroadcastException>(() => BxfCodec.Read("<BxfMessage>bad\uD800</BxfMessage>")).ErrorCode);
        Assert.Equal("BXF_MALFORMED_XML", Assert.Throws<BroadcastException>(() => BxfCodec.Read([.. "<BxfMessage>"u8, 0xFF, .. "</BxfMessage>"u8])).ErrorCode);

        Assert.Equal("EBUCORE_MALFORMED_XML", Assert.Throws<BroadcastException>(() => EbuCoreCodec.Read("<ebuCoreMain>bad\uDC00</ebuCoreMain>")).ErrorCode);
        Assert.Equal("EBUCORE_MALFORMED_XML", Assert.Throws<BroadcastException>(() => EbuCoreCodec.Read([.. "<ebuCoreMain>"u8, 0xFF, .. "</ebuCoreMain>"u8])).ErrorCode);

        Assert.Equal("SCTE224_MALFORMED_XML", Assert.Throws<BroadcastException>(() => Scte224Codec.Read("<Media>bad\uD800</Media>")).ErrorCode);
        Assert.Equal("SCTE224_MALFORMED_XML", Assert.Throws<BroadcastException>(() => Scte224Codec.Read([.. "<Media>"u8, 0xFF, .. "</Media>"u8])).ErrorCode);
    }
}
