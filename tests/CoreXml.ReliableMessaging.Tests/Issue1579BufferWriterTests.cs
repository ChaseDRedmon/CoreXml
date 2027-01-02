using System.Buffers;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.ReliableMessaging.Tests;

[TestFixture]
public sealed class Issue1579BufferWriterTests
{
    [Test]
    public void AllSerializeBufferWriterOverloads_MatchByteArrayOverloadsByteForByte()
    {
        var createSeq = new WsRmCreateSequence("https://client.example.invalid/acks", "urn:offer-1", TimeSpan.FromMinutes(10));
        var createResp = new WsRmCreateSequenceResponse("urn:seq-1", TimeSpan.FromMinutes(10), "https://server.example.invalid/acks");
        var seqHeader = new WsRmSequenceHeader("urn:seq-1", 42UL, mustUnderstand: true);
        var ackHeader = new WsRmSequenceAcknowledgement("urn:seq-1", [new WsRmMessageRange(1UL, 5UL)], [6UL], Final: false, None: false);
        var ackReq = new WsRmAckRequested("urn:seq-1", MustUnderstand: true);
        var closeSeq = new WsRmCloseSequence("urn:seq-1", LastMessageNumber: 42UL);
        var termSeq = new WsRmTerminateSequence("urn:seq-1", LastMessageNumber: 42UL);
        var singleHeaderSet = new WsRmHeaderSet(Sequence: seqHeader);
        var headerSet = new WsRmHeaderSet(
            Sequence: seqHeader,
            SequenceAcknowledgements: [ackHeader],
            AckRequested: ackReq);

        AssertMatches(WsRmHeaderCodec.SerializeCreateSequence(createSeq), w => WsRmHeaderCodec.SerializeCreateSequence(w, createSeq));
        AssertMatches(WsRmHeaderCodec.SerializeCreateSequenceResponse(createResp), w => WsRmHeaderCodec.SerializeCreateSequenceResponse(w, createResp));
        AssertMatches(WsRmHeaderCodec.SerializeSequence(seqHeader), w => WsRmHeaderCodec.SerializeSequence(w, seqHeader));
        AssertMatches(WsRmHeaderCodec.SerializeSequenceAcknowledgement(ackHeader), w => WsRmHeaderCodec.SerializeSequenceAcknowledgement(w, ackHeader));
        AssertMatches(WsRmHeaderCodec.SerializeAckRequested(ackReq), w => WsRmHeaderCodec.SerializeAckRequested(w, ackReq));
        AssertMatches(WsRmHeaderCodec.SerializeCloseSequence(closeSeq), w => WsRmHeaderCodec.SerializeCloseSequence(w, closeSeq));
        AssertMatches(WsRmHeaderCodec.SerializeTerminateSequence(termSeq), w => WsRmHeaderCodec.SerializeTerminateSequence(w, termSeq));
        AssertMatches(WsRmHeaderCodec.SerializeHeaderSet(singleHeaderSet, wrapInSoap12Header: false), w => WsRmHeaderCodec.SerializeHeaderSet(w, singleHeaderSet, wrapInSoap12Header: false));
        AssertMatches(WsRmHeaderCodec.SerializeHeaderSet(headerSet, wrapInSoap12Header: true), w => WsRmHeaderCodec.SerializeHeaderSet(w, headerSet, wrapInSoap12Header: true));

        // Null destination checks
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeCreateSequence(null!, createSeq));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeCreateSequenceResponse(null!, createResp));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeSequence(null!, seqHeader));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeSequenceAcknowledgement(null!, ackHeader));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeAckRequested(null!, ackReq));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeCloseSequence(null!, closeSeq));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeTerminateSequence(null!, termSeq));
        Should.Throw<ArgumentNullException>(() => WsRmHeaderCodec.SerializeHeaderSet(null!, headerSet));
    }

    [Test]
    public void BufferWriterOverloads_ExceedingMaxHeaderBytes_ThrowWsRmLimitExceeded()
    {
        var tinyLimits = new WsRmLimits { MaxHeaderBytes = 32 };
        var ackReq = new WsRmAckRequested("urn:seq-1");
        var headerSet = new WsRmHeaderSet(AckRequested: ackReq);

        WsRmException ex1 = Should.Throw<WsRmException>(() =>
            WsRmHeaderCodec.SerializeAckRequested(new ArrayBufferWriter<byte>(), ackReq, tinyLimits));
        ex1.FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);

        WsRmException ex2 = Should.Throw<WsRmException>(() =>
            WsRmHeaderCodec.SerializeHeaderSet(new ArrayBufferWriter<byte>(), headerSet, wrapInSoap12Header: true, tinyLimits));
        ex2.FailureKind.ShouldBe(WsRmFailureKind.LimitExceeded);
    }

    private static void AssertMatches(byte[] expected, Action<IBufferWriter<byte>> write)
    {
        var buf = new ArrayBufferWriter<byte>();
        write(buf);
        buf.WrittenSpan.SequenceEqual(expected).ShouldBeTrue();
    }
}
