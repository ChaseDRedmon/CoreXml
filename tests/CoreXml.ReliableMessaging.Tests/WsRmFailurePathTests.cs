using System.Text;
using CoreXml.ReliableMessaging;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.ReliableMessaging.Tests;

[TestFixture]
public sealed class WsRmFailurePathTests
{
    [Test]
    public void WriteMethods_ValidateAllFieldsBeforeEmittingAnyXml()
    {
        var limits = new WsRmLimits { MaxIdentifierLength = 16, MaxMessageNumber = 10 };

        // WriteCreateSequence: negative Expires must fail before writing <wsrm:CreateSequence>
        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteCreateSequence(
            w,
            new WsRmCreateSequence("urn:acks", OfferIdentifier: null, Expires: TimeSpan.FromSeconds(-1)),
            limits), typeof(ArgumentOutOfRangeException));

        // WriteCreateSequenceResponse: oversized AcceptAcksToAddress must fail before writing
        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteCreateSequenceResponse(
            w,
            new WsRmCreateSequenceResponse("urn:seq-1", TimeSpan.FromMinutes(1), new string('x', 32)),
            limits), typeof(WsRmException));

        // WriteSequenceAcknowledgement: None + Range AND out-of-range Nack must fail before writing
        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteSequenceAcknowledgement(
            w,
            new WsRmSequenceAcknowledgement("urn:seq-1", [new WsRmMessageRange(1, 2)], [], Final: false, None: true),
            limits), typeof(WsRmException));

        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteSequenceAcknowledgement(
            w,
            new WsRmSequenceAcknowledgement("urn:seq-1", [], [999UL], Final: false, None: false),
            limits), typeof(WsRmException));

        // WriteCloseSequence & WriteTerminateSequence: invalid LastMessageNumber must fail before writing
        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteCloseSequence(
            w,
            new WsRmCloseSequence("urn:seq-1", LastMessageNumber: 999UL),
            limits), typeof(WsRmException));

        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteTerminateSequence(
            w,
            new WsRmTerminateSequence("urn:seq-1", LastMessageNumber: 0UL),
            limits), typeof(WsRmException));

        // WriteHeaderSet: invalid second block must fail before writing first block
        AssertWritesZeroBytes(w => WsRmHeaderCodec.WriteHeaderSet(
            w,
            new WsRmHeaderSet
            {
                AckRequested = new WsRmAckRequested("urn:seq-1"),
                CloseSequence = new WsRmCloseSequence("urn:seq-1", LastMessageNumber: 999UL)
            },
            limits), typeof(WsRmException));
    }

    [Test]
    public void SequenceManager_CloseAndTerminate_DoNotMutateStateWhenAckLimitExceeded()
    {
        var limits = new WsRmLimits { MaxAcknowledgementRanges = 1, MaxWindowSize = 16 };
        var mgr = new WsRmSequenceManager(limits);
        mgr.RegisterInboundSequence("urn:seq-atomic");
        // Create 2 disjoint ranges: {1} and {3} -> BuildAcknowledgementCore exceeds MaxAcknowledgementRanges=1
        mgr.RecordInboundMessage("urn:seq-atomic", 1);
        mgr.RecordInboundMessage("urn:seq-atomic", 3);

        WsRmException closeEx = Should.Throw<WsRmException>(() => mgr.CloseSequence("urn:seq-atomic", lastMessageNumber: 5));
        closeEx.FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);

        // Sequence must remain Active (still accepting message 2!) and LastMessageNumber must remain null.
        WsRmDeliveryResult r = mgr.RecordInboundMessage("urn:seq-atomic", 2);
        r.Status.ShouldBe(WsRmDeliveryStatus.Delivered);
        // Now contiguous 1..3 -> single range -> TerminateSequence succeeds cleanly
        WsRmSequenceAcknowledgement termAck = mgr.TerminateSequence("urn:seq-atomic", lastMessageNumber: 3);
        termAck.Final.ShouldBeTrue();
    }

    [Test]
    public void HeaderCodec_ParseAndSerialize_NormalizeXmlErrorsAndScrubWireText()
    {
        const string sentinel = "SECRET_WIRE_VALUE_999";
        byte[] badUintXml = Encoding.UTF8.GetBytes(
            "<wsrm:SequenceAcknowledgement xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\">" +
            "<wsrm:Identifier>urn:seq-1</wsrm:Identifier>" +
            $"<wsrm:AcknowledgementRange Lower=\"{sentinel}\" Upper=\"2\"/>" +
            "</wsrm:SequenceAcknowledgement>");

        WsRmException parseEx = Should.Throw<WsRmException>(() => WsRmHeaderCodec.Parse(badUintXml));
        parseEx.FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
        parseEx.Message.ShouldNotContain(sentinel);

        // Serialize exceeding MaxHeaderBytes must throw WsRmException(LimitExceeded), not raw XmlProcessingException
        var tinyLimits = new WsRmLimits { MaxHeaderBytes = 32 };
        WsRmException serEx = Should.Throw<WsRmException>(() =>
            WsRmHeaderCodec.SerializeAckRequested(new WsRmAckRequested("urn:seq-1"), tinyLimits));
        serEx.FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);

        // SequenceManager unknown identifier must not echo wire identifier
        var mgr = new WsRmSequenceManager();
        WsRmException mgrEx = Should.Throw<WsRmException>(() => mgr.NextOutboundMessageNumber(sentinel));
        mgrEx.FailureKind.ShouldBe(WsRmFailureKind.SequenceNotFound);
        mgrEx.Message.ShouldNotContain(sentinel);
    }

    private static void AssertWritesZeroBytes(Action<Utf8XmlWriter> writeAction, Type expectedExceptionType)
    {
        using var buffer = new XmlPooledBufferWriter(256);
        using var writer = new Utf8XmlWriter(buffer, new XmlWriterOptions { NamespaceMode = true });
        Exception ex = Should.Throw<Exception>(() => writeAction(writer));
        ex.GetType().ShouldBe(expectedExceptionType);
        buffer.WrittenCount.ShouldBe(0);
    }
}
