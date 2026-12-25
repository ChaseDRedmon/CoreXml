using CoreXml.ReliableMessaging;
using Xunit;

namespace CoreXml.ReliableMessaging.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void WsRmHeaderCodec_UnpairedSurrogateAndInvalidUtf8_ThrowWsRmInvalidMessage()
    {
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse("<Sequence>bad\uD800</Sequence>")).FailureKind);
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse([.. "<Sequence>"u8, 0xFF, .. "</Sequence>"u8])).FailureKind);
    }
}
