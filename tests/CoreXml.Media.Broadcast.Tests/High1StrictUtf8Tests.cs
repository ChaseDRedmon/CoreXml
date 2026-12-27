using CoreXml.Media.Broadcast;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.Broadcast.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void BroadcastCodecs_UnpairedSurrogateAndInvalidUtf8_ThrowBroadcastException()
    {
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => BxfCodec.Read("<BxfMessage>bad\uD800</BxfMessage>")).ErrorCode.ShouldBe("BXF_MALFORMED_XML");
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => BxfCodec.Read([.. "<BxfMessage>"u8, 0xFF, .. "</BxfMessage>"u8])).ErrorCode.ShouldBe("BXF_MALFORMED_XML");

        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => EbuCoreCodec.Read("<ebuCoreMain>bad\uDC00</ebuCoreMain>")).ErrorCode.ShouldBe("EBUCORE_MALFORMED_XML");
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => EbuCoreCodec.Read([.. "<ebuCoreMain>"u8, 0xFF, .. "</ebuCoreMain>"u8])).ErrorCode.ShouldBe("EBUCORE_MALFORMED_XML");

        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read("<Media>bad\uD800</Media>")).ErrorCode.ShouldBe("SCTE224_MALFORMED_XML");
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read([.. "<Media>"u8, 0xFF, .. "</Media>"u8])).ErrorCode.ShouldBe("SCTE224_MALFORMED_XML");
    }
}
