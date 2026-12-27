using CoreXml.ReliableMessaging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.ReliableMessaging.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void WsRmHeaderCodec_UnpairedSurrogateAndInvalidUtf8_ThrowWsRmInvalidMessage()
    {
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse("<Sequence>bad\uD800</Sequence>")).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse([.. "<Sequence>"u8, 0xFF, .. "</Sequence>"u8])).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
    }
}
