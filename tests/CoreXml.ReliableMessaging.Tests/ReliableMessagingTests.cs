using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.ReliableMessaging.Tests;

public sealed class ReliableMessagingTests
{
    [Test]
    public void Codec_round_trips_all_wsrm_11_12_headers_and_soap_wrapper()
    {
        var create = new WsRmCreateSequence("https://sender.example.invalid/acks", "urn:uuid:offer-1", TimeSpan.FromMinutes(15));
        WsRmHeaderSet parsedCreate = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeCreateSequence(create));
        parsedCreate.CreateSequence.ShouldBe(create);

        var createResp = new WsRmCreateSequenceResponse("urn:uuid:seq-1", TimeSpan.FromMinutes(15), "https://receiver.example.invalid/acks");
        WsRmHeaderSet parsedResp = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeCreateSequenceResponse(createResp));
        parsedResp.CreateSequenceResponse.ShouldBe(createResp);

        var seq = new WsRmSequenceHeader("urn:uuid:seq-1", 42, mustUnderstand: true);
        byte[] seqBytes = WsRmHeaderCodec.SerializeSequence(seq);
        WsRmHeaderCodec.TryParseSequenceHeader(seqBytes, out WsRmSequenceHeader? fastSeq).ShouldBeTrue();
        fastSeq.ShouldBe(seq);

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
        parsedHeaderBundle.Sequence.ShouldBe(seq);
        parsedHeaderBundle.SequenceAcknowledgements.ShouldNotBeNull();
        parsedHeaderBundle.SequenceAcknowledgements.ShouldHaveSingleItem();
        parsedHeaderBundle.SequenceAcknowledgements[0].AcknowledgementRanges.ShouldBe(ack.AcknowledgementRanges);
        parsedHeaderBundle.SequenceAcknowledgements[0].Nacks.ShouldBe(ack.Nacks);
        parsedHeaderBundle.SequenceAcknowledgements[0].Final.ShouldBeTrue();
        parsedHeaderBundle.AckRequested.ShouldBe(ackReq);

        WsRmHeaderSet parsedClose = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeCloseSequence(close));
        parsedClose.CloseSequence.ShouldBe(close);
        WsRmHeaderSet parsedTerm = WsRmHeaderCodec.Parse(WsRmHeaderCodec.SerializeTerminateSequence(terminate));
        parsedTerm.TerminateSequence.ShouldBe(terminate);
    }

    [Test]
    public void SequenceManager_handles_acks_gaps_duplicates_inorder_delivery_close_and_terminate()
    {
        var manager = new WsRmSequenceManager(version: WsRmVersion.Version12);
        WsRmCreateSequenceResponse created = manager.CreateSequence("urn:uuid:order-seq");
        manager.ActiveSequenceCount.ShouldBe(1);

        // Outbound numbering + ack tracking
        manager.NextOutboundMessageNumber(created.Identifier).ShouldBe(1UL);
        manager.NextOutboundMessageNumber(created.Identifier).ShouldBe(2UL);
        manager.NextOutboundMessageNumber(created.Identifier).ShouldBe(3UL);
        manager.ApplyAcknowledgement(
            created.Identifier,
            new WsRmSequenceAcknowledgement(created.Identifier, [new WsRmMessageRange(1, 2)], []));
        manager.IsOutboundAcknowledged(created.Identifier, 1).ShouldBeTrue();
        manager.IsOutboundAcknowledged(created.Identifier, 2).ShouldBeTrue();
        manager.IsOutboundAcknowledged(created.Identifier, 3).ShouldBeFalse();

        // Inbound delivery: 1 delivered, 3 buffered, 4 buffered, dup 1 & 3 suppressed, 2 releases [2, 3, 4]
        WsRmDeliveryResult r1 = manager.RecordInboundMessage(created.Identifier, 1);
        r1.Status.ShouldBe(WsRmDeliveryStatus.Delivered);
        r1.DeliveredMessages.ShouldBe([1UL]);

        WsRmDeliveryResult r3 = manager.RecordInboundMessage(created.Identifier, 3);
        r3.Status.ShouldBe(WsRmDeliveryStatus.Buffered);
        r3.DeliveredMessages.ShouldBeEmpty();

        WsRmDeliveryResult r4 = manager.RecordInboundMessage(created.Identifier, 4);
        r4.Status.ShouldBe(WsRmDeliveryStatus.Buffered);

        WsRmSequenceAcknowledgement gapAck = manager.BuildAcknowledgement(created.Identifier);
        gapAck.AcknowledgementRanges.ShouldBe([new WsRmMessageRange(1, 1), new WsRmMessageRange(3, 4)]);
        gapAck.Nacks.ShouldBe([2UL]);
        gapAck.None.ShouldBeFalse();

        manager.RecordInboundMessage(created.Identifier, 1).Status.ShouldBe(WsRmDeliveryStatus.Duplicate);
        manager.RecordInboundMessage(created.Identifier, 3).Status.ShouldBe(WsRmDeliveryStatus.Duplicate);

        WsRmDeliveryResult r2 = manager.RecordInboundMessage(created.Identifier, 2);
        r2.Status.ShouldBe(WsRmDeliveryStatus.Delivered);
        r2.DeliveredMessages.ShouldBe([2UL, 3UL, 4UL]);
        r2.HighestContiguous.ShouldBe(4UL);

        WsRmSequenceAcknowledgement fullAck = manager.BuildAcknowledgement(created.Identifier);
        fullAck.AcknowledgementRanges.ShouldBe([new WsRmMessageRange(1, 4)]);
        fullAck.Nacks.ShouldBeEmpty();

        WsRmSequenceAcknowledgement closeAck = manager.CloseSequence(created.Identifier, lastMessageNumber: 4);
        closeAck.Final.ShouldBeTrue();
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.RecordInboundMessage(created.Identifier, 5)).FailureKind.ShouldBe(WsRmFailureKind.SequenceClosed);

        WsRmSequenceAcknowledgement termAck = manager.TerminateSequence(created.Identifier, lastMessageNumber: 4);
        termAck.Final.ShouldBeTrue();
        manager.GetSnapshot(created.Identifier).State.ShouldBe(WsRmSequenceState.Terminated);
        manager.ActiveSequenceCount.ShouldBe(0);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.NextOutboundMessageNumber(created.Identifier)).FailureKind.ShouldBe(WsRmFailureKind.SequenceTerminated);
    }

    [Test]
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
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.CreateSequence("seq-3")).FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);

        // Window cap
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.RecordInboundMessage("seq-1", 5)).FailureKind.ShouldBe(WsRmFailureKind.WindowExceeded);
        // Overflow / zero / MaxMessageNumber cap
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.RecordInboundMessage("seq-1", 0)).FailureKind.ShouldBe(WsRmFailureKind.MessageNumberOverflow);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.RecordInboundMessage("seq-1", ulong.MaxValue)).FailureKind.ShouldBe(WsRmFailureKind.MessageNumberOverflow);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.RecordInboundMessage("seq-1", 6)).FailureKind.ShouldBe(WsRmFailureKind.MessageNumberOverflow);

        // DTD refusal
        const string dtdXml = "<!DOCTYPE s [<!ENTITY e 'x'>]><wsrm:Sequence xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>s</wsrm:Identifier><wsrm:MessageNumber>1</wsrm:MessageNumber></wsrm:Sequence>";
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dtdXml)).FailureKind.ShouldBe(WsRmFailureKind.DtdProhibited);

        // Comment inside Identifier rejected
        const string commentXml = "<wsrm:Sequence xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>s<!--x-->1</wsrm:Identifier><wsrm:MessageNumber>1</wsrm:MessageNumber></wsrm:Sequence>";
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(commentXml)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        // Overlapping AcknowledgementRange rejected
        const string overlapXml = """
            <wsrm:SequenceAcknowledgement xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:Identifier>s1</wsrm:Identifier>
              <wsrm:AcknowledgementRange Lower="1" Upper="5"/>
              <wsrm:AcknowledgementRange Lower="4" Upper="6"/>
            </wsrm:SequenceAcknowledgement>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(Encoding.UTF8.GetBytes(overlapXml))).FailureKind.ShouldBe(WsRmFailureKind.InvalidRange);
    }

    [Test]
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
                for (int i = 1; i < res.DeliveredMessages.Count; i++)
                    res.DeliveredMessages[i].ShouldBe(res.DeliveredMessages[i - 1] + 1);
                lock (gate)
                    delivered.AddRange(res.DeliveredMessages);
            }
            return ValueTask.CompletedTask;
        });

        delivered.Count.ShouldBe(count);
        delivered.Order().ShouldBe(Enumerable.Range(1, count).Select(i => (ulong)i));
        manager.GetSnapshot("concurrent-seq").HighestContiguous.ShouldBe((ulong)count);
    }

    [Test]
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
            final.Final.ShouldBeTrue();
            // Second terminate must fail rather than overwriting LastMessageNumber or wiping final ack.
            ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => mgr.TerminateSequence(id, lastMessageNumber: 99)).FailureKind.ShouldBe(WsRmFailureKind.SequenceTerminated);
        }
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => mgr.CreateSequence("s-overflow")).FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);
        mgr.RemoveSequence("s-0").ShouldBeTrue();
        mgr.CreateSequence("s-reclaimed");

        // Atomic ApplyAcknowledgement: if range 2 exceeds MaxAcknowledgementRanges, range 1 must not be committed.
        mgr.RecordInboundMessage("s-reclaimed", 1);
        mgr.ApplyAcknowledgement("s-reclaimed", new WsRmSequenceAcknowledgement("s-reclaimed", [new WsRmMessageRange(1, 1)], []));
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => mgr.ApplyAcknowledgement(
                "s-reclaimed",
                new WsRmSequenceAcknowledgement("s-reclaimed", [new WsRmMessageRange(3, 3), new WsRmMessageRange(5, 5)], []))).FailureKind.ShouldBe(            WsRmFailureKind.LimitExceeded);
        mgr.IsOutboundAcknowledged("s-reclaimed", 3).ShouldBeFalse();

        // <None/> combined with ranges or Nacks rejected on both write and parse.
        var badNone = new WsRmSequenceAcknowledgement("s1", [new WsRmMessageRange(1, 1)], [], None: true);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.SerializeSequenceAcknowledgement(badNone)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
        const string badNoneXml = """
            <wsrm:SequenceAcknowledgement xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:Identifier>s1</wsrm:Identifier>
              <wsrm:None/>
              <wsrm:AcknowledgementRange Lower="1" Upper="1"/>
            </wsrm:SequenceAcknowledgement>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(badNoneXml)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        // Duplicate Identifier and LastMsgNumber rejected.
        const string dupAckId = "<wsrm:SequenceAcknowledgement xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>a</wsrm:Identifier><wsrm:Identifier>b</wsrm:Identifier><wsrm:None/></wsrm:SequenceAcknowledgement>";
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupAckId)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
        const string dupLast = "<wsrm:CloseSequence xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><wsrm:Identifier>a</wsrm:Identifier><wsrm:LastMsgNumber>1</wsrm:LastMsgNumber><wsrm:LastMsgNumber>2</wsrm:LastMsgNumber></wsrm:CloseSequence>";
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupLast)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        // wsrm:Sequence inside s:Body rejected; duplicate s:Header rejected.
        const string seqInBody = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:wsrm=\"http://docs.oasis-open.org/ws-rx/wsrm/200702\"><s:Body><wsrm:Sequence><wsrm:Identifier>s</wsrm:Identifier><wsrm:MessageNumber>1</wsrm:MessageNumber></wsrm:Sequence></s:Body></s:Envelope>";
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(seqInBody)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
        const string dupSoapHeader = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Header/><s:Header/></s:Envelope>";
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupSoapHeader)).FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
    }

    [Test]
    public void SequenceManager_Duplicate_Wins_Over_Capacity_Limit()
    {
        var manager = new WsRmSequenceManager(new WsRmLimits { MaxActiveSequences = 1 });
        manager.CreateSequence("seq-only");
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.CreateSequence("seq-only")).FailureKind.ShouldBe(WsRmFailureKind.DuplicateSequence);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.RegisterInboundSequence("seq-only")).FailureKind.ShouldBe(WsRmFailureKind.DuplicateSequence);
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => manager.CreateSequence("seq-other")).FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);
    }

    [Test]
    public void Codec_resolves_attribute_order_mustUnderstand_and_ignores_unprefixed_attribute()
    {
        // SOAP 1.2: s:mustUnderstand="true" appearing BEFORE xmlns:s on Sequence and AckRequested
        const string soap12SeqBeforeXmlns = """
            <wsrm:Sequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                           s:mustUnderstand="true"
                           xmlns:s="http://www.w3.org/2003/05/soap-envelope">
              <wsrm:Identifier>urn:seq:12</wsrm:Identifier>
              <wsrm:MessageNumber>1</wsrm:MessageNumber>
            </wsrm:Sequence>
            """;
        WsRmHeaderSet parsed12Seq = WsRmHeaderCodec.Parse(soap12SeqBeforeXmlns);
        parsed12Seq.Sequence.ShouldNotBeNull();
        parsed12Seq.Sequence.MustUnderstand.ShouldBeTrue();

        const string soap12AckReqBeforeXmlns = """
            <wsrm:AckRequested xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                               s:mustUnderstand="1"
                               xmlns:s="http://www.w3.org/2003/05/soap-envelope">
              <wsrm:Identifier>urn:seq:12</wsrm:Identifier>
            </wsrm:AckRequested>
            """;
        WsRmHeaderSet parsed12AckReq = WsRmHeaderCodec.Parse(soap12AckReqBeforeXmlns);
        parsed12AckReq.AckRequested.ShouldNotBeNull();
        parsed12AckReq.AckRequested.MustUnderstand.ShouldBeTrue();

        // SOAP 1.1: s:mustUnderstand="1" appearing BEFORE xmlns:s on Sequence and AckRequested
        const string soap11SeqBeforeXmlns = """
            <wsrm:Sequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                           s:mustUnderstand="1"
                           xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
              <wsrm:Identifier>urn:seq:11</wsrm:Identifier>
              <wsrm:MessageNumber>2</wsrm:MessageNumber>
            </wsrm:Sequence>
            """;
        WsRmHeaderSet parsed11Seq = WsRmHeaderCodec.Parse(soap11SeqBeforeXmlns);
        parsed11Seq.Sequence.ShouldNotBeNull();
        parsed11Seq.Sequence.MustUnderstand.ShouldBeTrue();

        const string soap11AckReqBeforeXmlns = """
            <wsrm:AckRequested xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                               s:mustUnderstand="true"
                               xmlns:s="http://schemas.xmlsoap.org/soap/envelope/">
              <wsrm:Identifier>urn:seq:11</wsrm:Identifier>
            </wsrm:AckRequested>
            """;
        WsRmHeaderSet parsed11AckReq = WsRmHeaderCodec.Parse(soap11AckReqBeforeXmlns);
        parsed11AckReq.AckRequested.ShouldNotBeNull();
        parsed11AckReq.AckRequested.MustUnderstand.ShouldBeTrue();

        // Unprefixed mustUnderstand="true" under default SOAP 1.2 or SOAP 1.1 xmlns must NOT match (XML Namespaces: unprefixed attributes are unnamespaced).
        const string unprefixedSoap12 = """
            <wsrm:Sequence xmlns="http://www.w3.org/2003/05/soap-envelope"
                           xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                           mustUnderstand="true">
              <wsrm:Identifier>urn:seq:unpref12</wsrm:Identifier>
              <wsrm:MessageNumber>1</wsrm:MessageNumber>
            </wsrm:Sequence>
            """;
        WsRmHeaderSet parsedUnpref12 = WsRmHeaderCodec.Parse(unprefixedSoap12);
        parsedUnpref12.Sequence.ShouldNotBeNull();
        parsedUnpref12.Sequence.MustUnderstand.ShouldBeFalse();

        const string unprefixedSoap11 = """
            <wsrm:AckRequested xmlns="http://schemas.xmlsoap.org/soap/envelope/"
                               xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                               mustUnderstand="1">
              <wsrm:Identifier>urn:seq:unpref11</wsrm:Identifier>
            </wsrm:AckRequested>
            """;
        WsRmHeaderSet parsedUnpref11 = WsRmHeaderCodec.Parse(unprefixedSoap11);
        parsedUnpref11.AckRequested.ShouldNotBeNull();
        parsedUnpref11.AckRequested.MustUnderstand.ShouldBeFalse();

        // Duplicate expanded mustUnderstand via two prefixes bound to the same SOAP namespace must be rejected.
        const string dupExpandedMustUnderstand = """
            <wsrm:Sequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                           xmlns:s1="http://www.w3.org/2003/05/soap-envelope"
                           xmlns:s2="http://www.w3.org/2003/05/soap-envelope"
                           s1:mustUnderstand="true"
                           s2:mustUnderstand="false">
              <wsrm:Identifier>urn:seq:dup-attr</wsrm:Identifier>
              <wsrm:MessageNumber>1</wsrm:MessageNumber>
            </wsrm:Sequence>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupExpandedMustUnderstand))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
    }

    [Test]
    public void Codec_handles_self_declared_acknowledgement_range_and_ignores_foreign_namespace()
    {
        const string selfDeclaredRangesXml = """
            <wsrm:SequenceAcknowledgement xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <Identifier xmlns="http://docs.oasis-open.org/ws-rx/wsrm/200702">urn:seq:ranges</Identifier>
              <AcknowledgementRange xmlns="http://docs.oasis-open.org/ws-rx/wsrm/200702" Lower="1" Upper="5"/>
              <r:AcknowledgementRange xmlns:r="http://docs.oasis-open.org/ws-rx/wsrm/200702" Lower="7" Upper="9"/>
            </wsrm:SequenceAcknowledgement>
            """;
        WsRmHeaderSet parsed = WsRmHeaderCodec.Parse(selfDeclaredRangesXml);
        parsed.SequenceAcknowledgements.ShouldNotBeNull();
        parsed.SequenceAcknowledgements.ShouldHaveSingleItem();
        parsed.SequenceAcknowledgements[0].Identifier.ShouldBe("urn:seq:ranges");
        parsed.SequenceAcknowledgements[0].AcknowledgementRanges.ShouldBe([new WsRmMessageRange(1, 5), new WsRmMessageRange(7, 9)]);

        // Foreign-namespace <AcknowledgementRange xmlns="urn:other"/> under default WS-RM namespace must be ignored.
        const string foreignRangeXml = """
            <SequenceAcknowledgement xmlns="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <Identifier>urn:seq:foreign</Identifier>
              <AcknowledgementRange xmlns="urn:other" Lower="1" Upper="5"/>
              <None/>
            </SequenceAcknowledgement>
            """;
        WsRmHeaderSet parsedForeign = WsRmHeaderCodec.Parse(foreignRangeXml);
        parsedForeign.SequenceAcknowledgements.ShouldNotBeNull();
        parsedForeign.SequenceAcknowledgements.ShouldHaveSingleItem();
        parsedForeign.SequenceAcknowledgements[0].None.ShouldBeTrue();
        parsedForeign.SequenceAcknowledgements[0].AcknowledgementRanges.ShouldBeEmpty();
    }

    [Test]
    public void Codec_rejects_duplicate_lifecycle_header_and_nested_singleton_blocks()
    {
        const string dupCreate = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                        xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <s:Body>
                <wsrm:CreateSequence><wsrm:AcksTo><wsa:Address>https://a.example.invalid</wsa:Address></wsrm:AcksTo></wsrm:CreateSequence>
                <wsrm:CreateSequence><wsrm:AcksTo><wsa:Address>https://b.example.invalid</wsa:Address></wsrm:AcksTo></wsrm:CreateSequence>
              </s:Body>
            </s:Envelope>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupCreate))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        const string dupCreateResp = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <s:Body>
                <wsrm:CreateSequenceResponse><wsrm:Identifier>s1</wsrm:Identifier></wsrm:CreateSequenceResponse>
                <wsrm:CreateSequenceResponse><wsrm:Identifier>s2</wsrm:Identifier></wsrm:CreateSequenceResponse>
              </s:Body>
            </s:Envelope>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupCreateResp))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        const string dupAckRequested = """
            <s:Header xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                      xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:AckRequested><wsrm:Identifier>s1</wsrm:Identifier></wsrm:AckRequested>
              <wsrm:AckRequested><wsrm:Identifier>s2</wsrm:Identifier></wsrm:AckRequested>
            </s:Header>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupAckRequested))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        const string dupClose = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <s:Body>
                <wsrm:CloseSequence><wsrm:Identifier>s1</wsrm:Identifier></wsrm:CloseSequence>
                <wsrm:CloseSequence><wsrm:Identifier>s2</wsrm:Identifier></wsrm:CloseSequence>
              </s:Body>
            </s:Envelope>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupClose))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        const string dupTerminate = """
            <s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"
                        xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <s:Body>
                <wsrm:TerminateSequence><wsrm:Identifier>s1</wsrm:Identifier></wsrm:TerminateSequence>
                <wsrm:TerminateSequence><wsrm:Identifier>s2</wsrm:Identifier></wsrm:TerminateSequence>
              </s:Body>
            </s:Envelope>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupTerminate))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        // Nested singleton duplicates: wsa:Address in AcksTo, wsrm:Identifier in Offer, wsrm:AcksTo in Accept.
        const string dupEndpointAddress = """
            <wsrm:CreateSequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                                 xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <wsrm:AcksTo>
                <wsa:Address>https://a.example.invalid</wsa:Address>
                <wsa:Address>https://b.example.invalid</wsa:Address>
              </wsrm:AcksTo>
            </wsrm:CreateSequence>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupEndpointAddress))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        const string dupOfferId = """
            <wsrm:CreateSequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                                 xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <wsrm:AcksTo><wsa:Address>https://a.example.invalid</wsa:Address></wsrm:AcksTo>
              <wsrm:Offer>
                <wsrm:Identifier>o1</wsrm:Identifier>
                <wsrm:Identifier>o2</wsrm:Identifier>
              </wsrm:Offer>
            </wsrm:CreateSequence>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupOfferId))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        const string dupAcceptAcksTo = """
            <wsrm:CreateSequenceResponse xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702"
                                         xmlns:wsa="http://www.w3.org/2005/08/addressing">
              <wsrm:Identifier>s1</wsrm:Identifier>
              <wsrm:Accept>
                <wsrm:AcksTo><wsa:Address>https://a.example.invalid</wsa:Address></wsrm:AcksTo>
                <wsrm:AcksTo><wsa:Address>https://b.example.invalid</wsa:Address></wsrm:AcksTo>
              </wsrm:Accept>
            </wsrm:CreateSequenceResponse>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupAcceptAcksTo))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);

        // Leading zero sentinel bypass: <wsrm:MessageNumber>0</wsrm:MessageNumber> followed by a second valid value must fail closed immediately.
        const string zeroThenValidMsgNo = """
            <wsrm:Sequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:Identifier>urn:seq:1</wsrm:Identifier>
              <wsrm:MessageNumber>0</wsrm:MessageNumber>
              <wsrm:MessageNumber>1</wsrm:MessageNumber>
            </wsrm:Sequence>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(zeroThenValidMsgNo))
            .FailureKind.ShouldBe(WsRmFailureKind.MessageNumberOverflow);

        const string dupValidMsgNo = """
            <wsrm:Sequence xmlns:wsrm="http://docs.oasis-open.org/ws-rx/wsrm/200702">
              <wsrm:Identifier>urn:seq:1</wsrm:Identifier>
              <wsrm:MessageNumber>1</wsrm:MessageNumber>
              <wsrm:MessageNumber>2</wsrm:MessageNumber>
            </wsrm:Sequence>
            """;
        ShouldlyTestExtensions.ShouldThrowExact<WsRmException>(() => WsRmHeaderCodec.Parse(dupValidMsgNo))
            .FailureKind.ShouldBe(WsRmFailureKind.InvalidMessage);
    }
}
