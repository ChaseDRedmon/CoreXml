using System.Buffers;
using System.Text;
using CoreXml.Linking;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Media.Dash.Tests;

[TestFixture]
public sealed class DashFailurePathTests
{
    [Test]
    public void DashMpdReader_OversizedString_EnforcesMaxDocumentBytesBeforeRenting()
    {
        string big = "<MPD>" + new string('X', 200) + "</MPD>";
        DashException ex = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
            DashMpdReader.Read(big, new DashLimits { MaxDocumentBytes = 64 }));
        ex.ErrorCode.ShouldBe("DASH_DOC_TOO_LARGE");

        // Multi-byte UTF-8: char length <= 64, UTF-8 byte count > 64.
        string multiByte = "<MPD>" + new string('\u4E2D', 30) + "</MPD>";
        multiByte.Length.ShouldBeLessThanOrEqualTo(64);
        ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
            DashMpdReader.Read(multiByte, new DashLimits { MaxDocumentBytes = 64 }))
            .ErrorCode.ShouldBe("DASH_DOC_TOO_LARGE");
    }

    [Test]
    public void DashMpdReaderAndPatcher_MalformedOrInvalidWireValues_WrapAndScrub()
    {
        DashException patchEx = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
            DashMpdPatcher.ParsePatch("<Patch><broken"u8));
        patchEx.ErrorCode.ShouldBe("DASH_MALFORMED_XML");
        patchEx.InnerException.ShouldBeNull();

        DashException mpdEx = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
            DashMpdReader.Read("<MPD><broken"u8));
        mpdEx.ErrorCode.ShouldBe("DASH_MALFORMED_XML");
        mpdEx.InnerException.ShouldBeNull();

        const string secret = "SECRET_WIRE_DUR_999";
        DashException durEx = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
            DashDuration.Parse(secret));
        durEx.ErrorCode.ShouldBe("DASH_INVALID_DURATION");
        durEx.Message.ShouldNotContain(secret, Shouldly.Case.Sensitive);

        const string secretSelector = "/SECRET_SELECTOR_XYZ";
        DashException selEx = ShouldlyTestExtensions.ShouldThrowExact<DashException>(() =>
            DashMpdPatcher.ApplyPatch(
                new DashMpd(),
                new DashPatchDocument(null, null, [new DashPatchOperation(DashPatchOperationKind.Remove, secretSelector)])));
        selEx.ErrorCode.ShouldBe("DASH_PATCH_SELECTOR_UNSUPPORTED");
        selEx.Message.ShouldNotContain(secretSelector, Shouldly.Case.Sensitive);
    }

    [Test]
    public void DashMpdWriter_Write_FaultingSink_DisposesWriterAndPropagatesFault()
    {
        var mpd = new DashMpd { Periods = [new DashPeriod { Id = "p1" }] };
        Should.Throw<IOException>(() => DashMpdWriter.Write(mpd, new FaultingBufferWriter()));
    }

    [Test]
    public async Task DashXLinkPolicy_ResolveAsyncAndResolvePeriodXLinksAsync_PreCanceledToken_ThrowsOperationCanceled()
    {
        var policy = new DashXLinkPolicy();
        var mpd = new DashMpd { Periods = [new DashPeriod { Id = "p1" }] };
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Should.ThrowAsync<OperationCanceledException>(() =>
            policy.ResolvePeriodXLinksAsync(mpd, cancellationToken: cts.Token).AsTask());

        var req = new XmlLinkRequest(new Uri("https://example.invalid/period.xml"), "https://example.invalid/period.xml", null, "period", null, "application/dash+xml");
        await Should.ThrowAsync<OperationCanceledException>(() =>
            policy.ResolveAsync(req, cts.Token).AsTask());
    }

    private sealed class FaultingBufferWriter : IBufferWriter<byte>
    {
        public void Advance(int count) => throw new IOException("Simulated sink fault");
        public Memory<byte> GetMemory(int sizeHint = 0) => throw new IOException("Simulated sink fault");
        public Span<byte> GetSpan(int sizeHint = 0) => throw new IOException("Simulated sink fault");
    }
}
