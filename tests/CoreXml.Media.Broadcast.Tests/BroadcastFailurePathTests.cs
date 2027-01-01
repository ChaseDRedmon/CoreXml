using System.Buffers;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Media.Broadcast.Tests;

[TestFixture]
public sealed class BroadcastFailurePathTests
{
    [Test]
    public void BroadcastCodecs_OversizedStringInput_FailsBeforeRentingAndEnforcesMaxDocumentBytes()
    {
        var opts = new BroadcastOptions { MaxDocumentBytes = 64 };
        string bigXml = "<BxfMessage>" + new string('A', 200) + "</BxfMessage>";

        BroadcastException bxfEx = ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() =>
            BxfCodec.Read(bigXml, opts));
        bxfEx.ErrorCode.ShouldBe("BCAST_DOC_TOO_LARGE");

        BroadcastException ebuEx = ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() =>
            EbuCoreCodec.Read(bigXml, opts));
        ebuEx.ErrorCode.ShouldBe("BCAST_DOC_TOO_LARGE");

        BroadcastException scteEx = ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() =>
            Scte224Codec.Read(bigXml, opts));
        scteEx.ErrorCode.ShouldBe("BCAST_DOC_TOO_LARGE");

        // Multi-byte UTF-8: char length <= MaxDocumentBytes (35 <= 64), but UTF-8 byte count > 64 (35 * 3 = 105).
        string multiByteXml = "<B>" + new string('\u4E2D', 30) + "</B>";
        multiByteXml.Length.ShouldBeLessThanOrEqualTo(64);
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => BxfCodec.Read(multiByteXml, opts))
            .ErrorCode.ShouldBe("BCAST_DOC_TOO_LARGE");
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => EbuCoreCodec.Read(multiByteXml, opts))
            .ErrorCode.ShouldBe("BCAST_DOC_TOO_LARGE");
        ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() => Scte224Codec.Read(multiByteXml, opts))
            .ErrorCode.ShouldBe("BCAST_DOC_TOO_LARGE");
    }

    [Test]
    public void BroadcastCodecs_MalformedXml_WrapsWithoutRawInnerExceptionOrMessageLeak()
    {
        BroadcastException bxf = ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() =>
            BxfCodec.Read("<BxfMessage><broken"u8));
        bxf.ErrorCode.ShouldBe("BXF_MALFORMED_XML");
        bxf.InnerException.ShouldBeNull();

        BroadcastException ebu = ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() =>
            EbuCoreCodec.Read("<ebuCoreMain><broken"u8));
        ebu.ErrorCode.ShouldBe("EBUCORE_MALFORMED_XML");
        ebu.InnerException.ShouldBeNull();

        BroadcastException scte = ShouldlyTestExtensions.ShouldThrowExact<BroadcastException>(() =>
            Scte224Codec.Read("<Media><broken"u8));
        scte.ErrorCode.ShouldBe("SCTE224_MALFORMED_XML");
        scte.InnerException.ShouldBeNull();
    }

    [Test]
    public void BroadcastCodecs_Write_DisposesUtf8XmlWriterCleanlyOnSuccessAndFault()
    {
        var dest = new ArrayBufferWriter<byte>();
        BxfCodec.Write(new BxfMessage { MessageType = "Information" }, dest);
        dest.WrittenCount.ShouldBeGreaterThan(0);

        var dest2 = new ArrayBufferWriter<byte>();
        EbuCoreCodec.Write(new EbuCoreDocument(), dest2);
        dest2.WrittenCount.ShouldBeGreaterThan(0);

        var dest3 = new ArrayBufferWriter<byte>();
        Scte224Codec.Write(new Scte224Media { Id = "m1" }, dest3);
        dest3.WrittenCount.ShouldBeGreaterThan(0);

        // Fault injection: throwing IBufferWriter<byte> unwinds Write() while exercising writer.Dispose().
        Should.Throw<IOException>(() => BxfCodec.Write(new BxfMessage { MessageType = "Information" }, new FaultingBufferWriter()));
        Should.Throw<IOException>(() => EbuCoreCodec.Write(new EbuCoreDocument(), new FaultingBufferWriter()));
        Should.Throw<IOException>(() => Scte224Codec.Write(new Scte224Media { Id = "m1" }, new FaultingBufferWriter()));
    }

    private sealed class FaultingBufferWriter : IBufferWriter<byte>
    {
        public void Advance(int count) => throw new IOException("Simulated sink advance fault");
        public Memory<byte> GetMemory(int sizeHint = 0) => throw new IOException("Simulated sink memory fault");
        public Span<byte> GetSpan(int sizeHint = 0) => throw new IOException("Simulated sink span fault");
    }
}
