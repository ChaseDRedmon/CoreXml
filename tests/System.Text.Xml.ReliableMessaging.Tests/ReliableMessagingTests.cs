using System.Text;
using System.Text.Xml.ReliableMessaging;
using Xunit;

namespace SystemTextXml.ReliableMessaging.Tests;

public sealed class ReliableMessagingTests
{
    [Fact]
    public void Codec_round_trips_all_wsrm_11_12_headers_and_soap_wrapper()
    {
        var create = new WsRmCreateSequence("https://sender.example.invalid/acks", "urn:uuid:offer-1", TimeSpan.FromMinutes(15));
        WsRmHeaderSet parsedCreate = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeCreateSequence(create));
        Assert.Equal(create, parsedCreate.CreateSequence);

        var createResp = new WsRmCreateSequenceResponse("urn:uuid:seq-1", TimeSpan.FromMinutes(15), "https://receiver.example.invalid/acks");
        WsRmHeaderSet parsedResp = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeCreateSequenceResponse(createResp));
        Assert.Equal(createResp, parsedResp.CreateSequenceResponse);

        var seq = new WsRmSequenceHeader("urn:uuid:seq-1", 42, mustUnderstand: true);
        byte[] seqBytes = WsRmHeaderCodec.SerializeSequence(seq);
        Assert.True(WsRmHeaderCodec.TryParseSequenceHeader(seqBytes, out WsRmSequenceHeader? fastSeq));
        Assert.Equal(seq, fastSeq);

        var ack = new WsRmSequenceAcknowledgement(
            "urn:uuid:seq-1",
            [new WsRmMessageRange(1, 3), new WsRmMessageRange(5, 7)],
            [4UL],
            Final: true,
            None: false);
        var ackReq = new WsRmAckRequested("urn:uuid:seq-1", MustUnderstand: true);
        var close = new WsRmCloseSequence("urn:uuid:seq-1", 7);
        var terminate = new WsRmTerminateSequence("urn:uuid:seq-1", 7);

        byte[] headerBundleBytes = WsRmHeaderCodec.SerializeHeaderSet(
            new WsRmHeaderSet(Sequence: seq, SequenceAcknowledgements: [ack], AckRequested: ackReq),
            wrapInSoap12Header: true);
        WsRmHeaderSet parsedHeaderBundle = WsRmHeaderCodec.Parse(headerBundleBytes);
        Assert.Equal(seq, parsedHeaderBundle.Sequence);
        Assert.NotNull(parsedHeaderBundle.SequenceAcknowledgements);
        Assert.Single(parsedHeaderBundle.SequenceAcknowledgements);
        Assert.Equal(ack.AcknowledgementRanges, parsedHeaderBundle.SequenceAcknowledgements[0].AcknowledgementRanges);
        Assert.Equal(ack.Nacks, parsedHeaderBundle.SequenceAcknowledgements[0].Nacks);
        Assert.True(parsedHeaderBundle.SequenceAcknowledgements[0].Final);
        Assert.Equal(ackReq, parsedHeaderBundle.AckRequested);

        WsRmHeaderSet parsedClose = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeCloseSequence(close));
        Assert.Equal(close, parsedClose.CloseSequence);
        WsRmHeaderSet parsedTerm = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeTerminateSequence(terminate));
        Assert.Equal(terminate, parsedTerm.TerminateSequence);
    }

    [Fact]
    public void SequenceManager_handles_acks_gaps_duplicates_inorder_delivery_close_and_terminate()
    {
        var manager = new WsRmSequenceManager(version: WsRmVersion.Version12);
        WsRmCreateSequenceResponse created = manager.CreateSequence("urn:uuid:order-seq");
        Assert.Equal(1, manager.ActiveSequenceCount);

        // Outbound numbering + ack tracking
        Assert.Equal(1UL, manager.NextOutboundMessageNumber(created.Identifier));
        Assert.Equal(2UL, manager.NextOutboundMessageNumber(created.Identifier));
        Assert.Equal(3UL, manager.NextOutboundMessageNumber(created.Identifier));
        manager.ApplyAcknowledgement(
            created.Identifier,
            new WsRmSequenceAcknowledgement(created.Identifier, [new WsRmMessageRange(1, 2)], []));
        Assert.True(manager.IsOutboundAcknowledged(created.Identifier, 1));
        Assert.True(manager.IsOutboundAcknowledged(created.Identifier, 2));
        Assert.False(manager.IsOutboundAcknowledged(created.Identifier, 3));

        // Inbound delivery: 1 delivered, 3 buffered, 4 buffered, dup 1 & 3 suppressed, 2 releases [2, 3, 4]
        WsRmDeliveryResult r1 = manager.RecordInboundMessage(created.Identifier, 1);
        Assert.Equal(WsRmDeliveryStatus.Delivered, r1.Status);
        Assert.Equal([1UL], r1.DeliveredMessages);

        WsRmDeliveryResult r3 = manager.RecordInboundMessage(created.Identifier, 3);
        Assert.Equal(WsRmDeliveryStatus.Buffered, r3.Status);
        Assert.Empty(r3.DeliveredMessages);

        WsRmDeliveryResult r4 = manager.RecordInboundMessage(created.Identifier, 4);
        Assert.Equal(WsRmDeliveryStatus.Buffered, r4.Status);

        WsRmSequenceAcknowledgement gapAck = manager.BuildAcknowledgement(created.Identifier);
        Assert.Equal([new WsRmMessageRange(1, 1), new WsRmMessageRange(3, 4)], gapAck.AcknowledgementRanges);
        Assert.Equal([2UL], gapAck.Nacks);
        Assert.False(gapAck.None);

        Assert.Equal(WsRmDeliveryStatus.Duplicate, manager.RecordInboundMessage(created.Identifier, 1).Status);
        Assert.Equal(WsRmDeliveryStatus.Duplicate, manager.RecordInboundMessage(created.Identifier, 3).Status);

        WsRmDeliveryResult r2 = manager.RecordInboundMessage(created.Identifier, 2);
        Assert.Equal(WsRmDeliveryStatus.Delivered, r2.Status);
        Assert.Equal([2UL, 3UL, 4UL], r2.DeliveredMessages);
        Assert.Equal(4UL, r2.HighestContiguous);

        WsRmSequenceAcknowledgement fullAck = manager.BuildAcknowledgement(created.Identifier);
        Assert.Equal([new WsRmMessageRange(1, 4)], fullAck.AcknowledgementRanges);
        Assert.Empty(fullAck.Nacks);

        WsRmSequenceAcknowledgement closeAck = manager.CloseSequence(created.Identifier, lastMessageNumber: 4);
        Assert.True(closeAck.Final);
        Assert.Equal(WsRmFailureKind.SequenceClosed, Assert.Throws<WsRmException>(() => manager.RecordInboundMessage(created.Identifier, 5)).FailureKind);

        WsRmSequenceAcknowledgement termAck = manager.TerminateSequence(created.Identifier, lastMessageNumber: 4);
        Assert.True(termAck.Final);
        Assert.Equal(WsRmSequenceState.Terminated, manager.GetSnapshot(created.Identifier).State);
        Assert.Equal(0, manager.ActiveSequenceCount);
        Assert.Equal(WsRmFailureKind.SequenceTerminated, Assert.Throws<WsRmException>(() => manager.NextOutboundMessageNumber(created.Identifier)).FailureKind);
    }

    [Fact]
    public void SequenceManager_and_codec_enforce_caps_overflow_and_dtd_refusal()
    {
        var strict = new WsRmLimits
        {
            MaxActiveSequences = 2,
            MaxWindowSize = 3,
            MaxMessageNumber = 5,
            MaxAcknowledgementRanges = 2,
            MaxNacks = 2,
            MaxIdentifierLength = 32,
        };
        var manager = new WsRmSequenceManager(strict);
        manager.CreateSequence("seq-1");
        manager.CreateSequence("seq-2");
        Assert.Equal(WsRmFailureKind.LimitExceeded, Assert.Throws<WsRmException>(() => manager.CreateSequence("seq-3")).FailureKind);

        // Window cap
        Assert.Equal(WsRmFailureKind.WindowExceeded, Assert.Throws<WsRmException>(() => manager.RecordInboundMessage("seq-1", 5)).FailureKind);
        // Overflow / zero / MaxMessageNumber cap
        Assert.Equal(WsRmFailureKind.MessageNumberOverflow, Assert.Throws<WsRmException>(() => manager.RecordInboundMessage("seq-1", 0)).FailureKind);
        Assert.Equal(WsRmFailureKind.MessageNumberOverflow, Assert.Throws<WsRmException>(() => manager.RecordInboundMessage("seq-1", ulong.MaxValue)).FailureKind);
        Assert.Equal(WsRmFailureKind.MessageNumberOverflow, Assert.Throws<WsRmException>(() => manager.RecordInboundMessage("seq-1", 6)).FailureKind);

        // DTD refusal
        const string dtdXml = "<!DOCTYPE s [<!ENTITY e 'x'>]><wsrm:Sequence xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>s</wsrm:Identifier><wsrm:MessageNumber>1</wsrm:MessageNumber></wsrm:Sequence>";
        Assert.Equal(WsRmFailureKind.DtdProhibited, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(dtdXml)).FailureKind);

        // Comment inside Identifier rejected
        const string commentXml = "<wsrm:Sequence xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>s<!--x-->1</wsrm:Identifier><wsrm:MessageNumber>1</wsrm:MessageNumber></wsrm:Sequence>";
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(commentXml)).FailureKind);

        // Overlapping AcknowledgementRange rejected
        const string overlapXml = """
            <wsrm:SequenceAcknowledgement xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:Identifier>s1</wsrm:Identifier>
              <wsrm:AcknowledgementRange Lower="1" Upper="5"/>
              <wsrm:AcknowledgementRange Lower="4" Upper="6"/>
            </wsrm:SequenceAcknowledgement>
            """;
        Assert.Equal(WsRmFailureKind.InvalidRange, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(overlapXml))).FailureKind);
    }

    [Fact]
    public async Task SequenceManager_supports_concurrent_out_of_order_delivery()
    {
        const int count = 200;
        var manager = new WsRmSequenceManager(new WsRmLimits { MaxWindowSize = count });
        manager.CreateSequence("concurrent-seq");

        var delivered = new List<ulong>();
        var gate = new Lock();

        await Parallel.ForEachAsync(Enumerable.Range(1, count).Reverse(), (num, _) =>
        {
            WsRmDeliveryResult res = manager.RecordInboundMessage("concurrent-seq", (ulong)num);
            if (res.DeliveredMessages.Count > 0)
            {
                lock (gate)
                    delivered.AddRange(res.DeliveredMessages);
            }
            return ValueTask.CompletedTask;
        });

        Assert.Equal(Enumerable.Range(1, count).Select(i => (ulong)i), delivered);
        Assert.Equal((ulong)count, manager.GetSnapshot("concurrent-seq").HighestContiguous);
    }

    [Fact]
    public void SequenceManager_and_codec_reject_retained_overflow_double_terminate_duplicates_and_body_headers()
    {
        var limits = new WsRmLimits { MaxActiveSequences = 2, MaxAcknowledgementRanges = 2 };
        var mgr = new WsRmSequenceManager(limits);

        // Repeated create + terminate without RemoveSequence must hit retained cap (4 * MaxActiveSequences = 8).
        for (int i = 0; i < 8; i++)
        {
            string id = $"s-{i}";
            mgr.CreateSequence(id);
            mgr.RecordInboundMessage(id, 1);
            WsRmSequenceAcknowledgement final = mgr.TerminateSequence(id, lastMessageNumber: 1);
            Assert.True(final.Final);
            // Second terminate must fail rather than overwriting LastMessageNumber or wiping final ack.
            Assert.Equal(WsRmFailureKind.SequenceTerminated, Assert.Throws<WsRmException>(() => mgr.TerminateSequence(id, lastMessageNumber: 99)).FailureKind);
        }
        Assert.Equal(WsRmFailureKind.LimitExceeded, Assert.Throws<WsRmException>(() => mgr.CreateSequence("s-overflow")).FailureKind);
        Assert.True(mgr.RemoveSequence("s-0"));
        mgr.CreateSequence("s-reclaimed");

        // Atomic ApplyAcknowledgement: if range 2 exceeds MaxAcknowledgementRanges, range 1 must not be committed.
        mgr.RecordInboundMessage("s-reclaimed", 1);
        mgr.ApplyAcknowledgement("s-reclaimed", new WsRmSequenceAcknowledgement("s-reclaimed", [new WsRmMessageRange(1, 1)], []));
        Assert.Equal(
            WsRmFailureKind.LimitExceeded,
            Assert.Throws<WsRmException>(() => mgr.ApplyAcknowledgement(
                "s-reclaimed",
                new WsRmSequenceAcknowledgement("s-reclaimed", [new WsRmMessageRange(3, 3), new WsRmMessageRange(5, 5)], []))).FailureKind);
        Assert.False(mgr.IsOutboundAcknowledged("s-reclaimed", 3));

        // <None/> combined with ranges or Nacks rejected on both write and parse.
        var badNone = new WsRmSequenceAcknowledgement("s1", [new WsRmMessageRange(1, 1)], [], None: true);
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.SerializeSequenceAcknowledgement(badNone)).FailureKind);
        const string badNoneXml = """
            <wsrm:SequenceAcknowledgement xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:Identifier>s1</wsrm:Identifier>
              <wsrm:None/>
              <wsrm:AcknowledgementRange Lower="1" Upper="1"/>
            </wsrm:SequenceAcknowledgement>
            """;
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(badNoneXml)).FailureKind);

        // Duplicate Identifier and LastMsgNumber rejected.
        const string dupAckId = "<wsrm:SequenceAcknowledgement xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>a</wsrm:Identifier><wsrm:Identifier>b</wsrm:Identifier><wsrm:None/></wsrm:SequenceAcknowledgement>";
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(dupAckId)).FailureKind);
        const string dupLast = "<wsrm:CloseSequence xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>a</wsrm:Identifier><wsrm:LastMsgNumber>1</wsrm:LastMsgNumber><wsrm:LastMsgNumber>2</wsrm:LastMsgNumber></wsrm:CloseSequence>";
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(dupLast)).FailureKind);

        // wsrm:Sequence inside s:Body rejected; duplicate s:Header rejected.
        const string seqInBody = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><s:Body><wsrm:Sequence><wsrm:Identifier>s</wsrm:Identifier><wsrm:MessageNumber>1</wsrm:MessageNumber></wsrm:Sequence></s:Body></s:Envelope>";
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(seqInBody)).FailureKind);
        const string dupSoapHeader = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Header/><s:Header/></s:Envelope>";
        Assert.Equal(WsRmFailureKind.InvalidMessage, Assert.Throws<WsRmException>(() => WsRmHeaderCodec.Parse(dupSoapHeader)).FailureKind);
    }

    [Fact]
    public void SequenceManager_Duplicate_Wins_Over_Capacity_Limit()
    {
        var manager = new WsRmSequenceManager(new WsRmLimits { MaxActiveSequences = 1 });
        manager.CreateSequence("seq-only");
        Assert.Equal(WsRmFailureKind.DuplicateSequence, Assert.Throws<WsRmException>(() => manager.CreateSequence("seq-only")).FailureKind);
        Assert.Equal(WsRmFailureKind.DuplicateSequence, Assert.Throws<WsRmException>(() => manager.RegisterInboundSequence("seq-only")).FailureKind);
        Assert.Equal(WsRmFailureKind.LimitExceeded, Assert.Throws<WsRmException>(() => manager.CreateSequence("seq-other")).FailureKind);
    }
}
