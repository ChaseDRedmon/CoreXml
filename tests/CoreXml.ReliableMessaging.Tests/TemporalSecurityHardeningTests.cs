using System.Text;
using CoreXml.ReliableMessaging;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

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
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("P")]
    [TestCase("PT")]
    [TestCase("P1DT")]
    [TestCase("P1D1D")]
    [TestCase("P1D1M")]
    [TestCase("PT1S1M")]
    [TestCase("PT.5S")]
    [TestCase("PT5.S")]
    [TestCase("PT1.2.3S")]
    [TestCase("P1.5Y")]
    [TestCase("P1.5M")]
    [TestCase("P1.5D")]
    [TestCase("PT1.5H")]
    [TestCase("PT1.5M")]
    [TestCase("-PT5S")]
    public void WsRm_ParseIsoDuration_RejectsMalformed(string bad)
    {
        WsRmException ex = ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml(bad))));
        ex.FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
    }
    [TestCase("P999999999999999999999999D")]
    [TestCase("PT999999999999999999999999S")]
    [TestCase("P999999999Y")]
    public void WsRm_ParseIsoDuration_Overflow_ThrowsLimitExceeded(string overflow)
    {
        WsRmException ex = ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml(overflow))));
        ex.FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);
    }

    [Test]
    public void WsRm_Duration_SupportsYearsMonths_SubMillisecondRoundTrip_AndRejectsNegative()
    {
        WsRmHeaderSet ymd = WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml(" \tP1Y1M2D\r\n")));
        ymd.CreateSequence!.Expires.ShouldBe(TimeSpan.FromDays(365 + 30 + 2));

        WsRmHeaderSet zero = WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(WrapExpiresXml("PT0S")));
        zero.CreateSequence!.Expires.ShouldBe(TimeSpan.Zero);

        TimeSpan halfMs = TimeSpan.FromTicks(5000);
        var createHalfMs = new WsRmCreateSequence("https://sender.example.invalid/acks", Expires: halfMs);
        byte[] halfMsBytes = WsRmHeaderCodec.SerializeCreateSequence(createHalfMs);
        Encoding.UTF8.GetString(halfMsBytes).ShouldContain("PT0.0005S",Shouldly.Case.Sensitive);
        WsRmHeaderSet parsedHalfMs = WsRmHeaderCodec.Parse(halfMsBytes);
        parsedHalfMs.CreateSequence!.Expires.ShouldBe(halfMs);

        TimeSpan singleTick = TimeSpan.FromTicks(1);
        var createTick = new WsRmCreateSequence("https://sender.example.invalid/acks", Expires: singleTick);
        byte[] tickBytes = WsRmHeaderCodec.SerializeCreateSequence(createTick);
        Encoding.UTF8.GetString(tickBytes).ShouldContain("PT0.0000001S",Shouldly.Case.Sensitive);
        WsRmHeaderSet parsedTick = WsRmHeaderCodec.Parse(tickBytes);
        parsedTick.CreateSequence!.Expires.ShouldBe(singleTick);

        var negative = new WsRmCreateSequence("https://sender.example.invalid/acks", Expires: TimeSpan.FromTicks(-1));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => WsRmHeaderCodec.SerializeCreateSequence(negative));
    }
}
