using System.Text;
using CoreXml.ReliableMessaging;
using Xunit;

namespace CoreXml.ReliableMessaging.Tests;

public sealed class TemporalSecurityHardeningTests
{
    private static string WrapExpiresXml(string expiresLexical) =>
        $"""
        <wsrm:CreateSequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702" xmlns:wsa="http://www.w3.org/2005/08/addressing">
          <wsrm:AcksTo><wsa:Address>https://sender.example.invalid/acks</wsa:Address></wsrm:AcksTo>
          <wsrm:Expires>{expiresLexical}</wsrm:Expires>
        </wsrm:CreateSequence>
        """;

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    [InlineData("P1D1D")]
    [InlineData("P1D1M")]
    [InlineData("PT1S1M")]
    [InlineData("PT.5S")]
    [InlineData("PT5.S")]
    [InlineData("PT1.2.3S")]
    [InlineData("P1.5Y")]
    [InlineData("P1.5M")]
    [InlineData("P1.5D")]
    [InlineData("PT1.5H")]
    [InlineData("PT1.5M")]
    [InlineData("-PT5S")]
    public void WsRm_ParseIsoDuration_RejectsMalformed(string bad)
    {
        WsRmException ex = Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml(bad))));
        Assert.Equal(WsRmFailureKind.InvalidMessage, ex.FailureKind);
    }

    [Theory]
    [InlineData("P999999999999999999999999D")]
    [InlineData("PT999999999999999999999999S")]
    [InlineData("P999999999Y")]
    public void WsRm_ParseIsoDuration_Overflow_ThrowsLimitExceeded(string overflow)
    {
        WsRmException ex = Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml(overflow))));
        Assert.Equal(WsRmFailureKind.LimitExceeded, ex.FailureKind);
    }

    [Fact]
    public void WsRm_Duration_SupportsYearsMonths_SubMillisecondRoundTrip_AndRejectsNegative()
    {
        WsRmHeaderSet ymd = WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml(" \tP1Y1M2D\r\n")));
        Assert.Equal(TimeSpan.FromDays(365 + 30 + 2), ymd.CreateSequence!.Expires);

        WsRmHeaderSet zero = WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml("PT0S")));
        Assert.Equal(TimeSpan.Zero, zero.CreateSequence!.Expires);

        TimeSpan halfMs = TimeSpan.FromTicks(5000);
        var createHalfMs = new WsRmCreateSequence("https://sender.example.invalid/acks", Expires: halfMs);
        byte[] halfMsBytes = WsRmHeaderCodec.SerializeCreateSequence(createHalfMs);
        Assert.Contains("PT0.0005S", Encoding.UTF8.GetString(halfMsBytes), StringComparison.Ordinal);
        WsRmHeaderSet parsedHalfMs = WsRmHeaderCodec.Parse(halfMsBytes);
        Assert.Equal(halfMs, parsedHalfMs.CreateSequence!.Expires);

        TimeSpan singleTick = TimeSpan.FromTicks(1);
        var createTick = new WsRmCreateSequence("https://sender.example.invalid/acks", Expires: singleTick);
        byte[] tickBytes = WsRmHeaderCodec.SerializeCreateSequence(createTick);
        Assert.Contains("PT0.0000001S", Encoding.UTF8.GetString(tickBytes), StringComparison.Ordinal);
        WsRmHeaderSet parsedTick = WsRmHeaderCodec.Parse(tickBytes);
        Assert.Equal(singleTick, parsedTick.CreateSequence!.Expires);

        var negative = new WsRmCreateSequence("https://sender.example.invalid/acks", Expires: TimeSpan.FromTicks(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => WsRmHeaderCodec.SerializeCreateSequence(negative));
    }
}
