using NUnit.Framework;
using Shouldly;

namespace CoreXml.CoreWCF.Tests;

public sealed class WsAddressingErrorScrubbingTests
{
    private const string SentinelPhi = "PHI-SSN-999-88-7777";

    [Test]
    public void Validate_InvalidUris_DoNotInterpolateUntrustedHeaderValues()
    {
        var badAction = new WsAddressingHeaders { Action = $"not-a-uri-{SentinelPhi}" };
        FormatException actionEx = Should.Throw<FormatException>(() => badAction.Validate(requireAction: true));
        actionEx.Message.ShouldNotContain(SentinelPhi);

        var badTo = new WsAddressingHeaders { Action = "urn:example:ok", To = $"bad-to-{SentinelPhi}" };
        FormatException toEx = Should.Throw<FormatException>(() => badTo.Validate(requireAction: true, requireTo: true));
        toEx.Message.ShouldNotContain(SentinelPhi);

        var badMsgId = new WsAddressingHeaders { Action = "urn:example:ok", MessageId = $"bad-id-{SentinelPhi}" };
        FormatException msgEx = Should.Throw<FormatException>(() => badMsgId.Validate(requireAction: true, requireMessageId: true));
        msgEx.Message.ShouldNotContain(SentinelPhi);
    }
}
