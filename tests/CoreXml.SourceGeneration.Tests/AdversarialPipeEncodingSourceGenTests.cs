using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.SourceGeneration.Tests;

[XmlRoot("note")]
public sealed class AdversarialNote
{
    [XmlAttribute("lang")]
    public string? Lang { get; set; }

    [XmlText]
    public string? Body { get; set; }
}

[XmlSerializable(typeof(AdversarialNote))]
public sealed partial class AdversarialNoteContext : XmlSerializerContext;

[TestFixture]
public sealed class AdversarialPipeEncodingSourceGenTests
{
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(5)]
    [TestCase(7)]
    public async Task SourceGen_ValidUtf8BomAndMultiByteUtf8_AndLeadingZeroNcr_MatchReflectionAcrossLiveAndCompletedPipe(int chunkSize)
    {
        const string xml = "<note lang=\"fr\">café 中 🧬 &#" +
            "0000000000000000000000000000000000000000000000000000000000000000" +
            "0000000000000000000000000000000000000000000000000000000000000000" +
            "0000000000000000000000000000000000000000000000000000000000000000" +
            "000000000000000000000000000000000000000000000000000000000000000065;</note>";
        byte[] payload = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(xml)];

        AdversarialNote? refl = XmlSerializer.Deserialize<AdversarialNote>(payload);
        AdversarialNote? sgSpan = XmlSerializer.Deserialize<AdversarialNote>(payload, AdversarialNoteContext.Default);
        sgSpan.ShouldNotBeNull();
        sgSpan!.Lang.ShouldBe(refl!.Lang);
        sgSpan.Body.ShouldBe("café 中 🧬 A");
        sgSpan.Body.ShouldBe(refl.Body);

        // Live incremental chunked PipeReader
        var livePipe = new StepPipeReader(payload, chunkSize);
        AdversarialNote? sgLive = await XmlSerializer.DeserializeAsync<AdversarialNote>(livePipe, AdversarialNoteContext.Default);
        sgLive!.Lang.ShouldBe("fr");
        sgLive.Body.ShouldBe("café 中 🧬 A");

        // Completed multi-segment PipeReader
        var completedPipe = PipeReader.Create(BuildSequence(payload, chunkSize));
        AdversarialNote? sgCompleted = await XmlSerializer.DeserializeAsync<AdversarialNote>(completedPipe, AdversarialNoteContext.Default);
        sgCompleted!.Lang.ShouldBe("fr");
        sgCompleted.Body.ShouldBe("café 中 🧬 A");

        // Explicit UTF-8 transport PipeReader
        var transportPipe = new StepPipeReader(payload, chunkSize);
        var sgTransport = (AdversarialNote?)await XmlSerializer.DeserializeUtf8TransportAsync(
            transportPipe, typeof(AdversarialNote), AdversarialNoteContext.Default);
        sgTransport!.Lang.ShouldBe("fr");
        sgTransport.Body.ShouldBe("café 中 🧬 A");
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task SourceGen_AdversarialEncodingsAndStringLeadingUfeff_RejectConsistentlyWithReflection(int chunkSize)
    {
        byte[][] badPayloads =
        [
            [0xFF, 0xFE, 0x00, 0x00, (byte)'<', 0, 0, 0],                             // UTF-32 LE BOM collision
            [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "<note/>"u8],                     // Double UTF-8 BOM
            [0xC0, 0xBC, .. "note/>"u8],                                              // Overlong '<'
            [.. "<note>"u8, 0xED, 0xA0, 0x80, .. "</note>"u8],                        // CESU-8 lone high surrogate
            [.. "<note>"u8, 0xF4, 0x90, 0x80, 0x80, .. "</note>"u8],                  // > U+10FFFF
            [0xEF, 0xBB, 0xBF, .. "<?xml version=\"1.0\" encoding=\"UTF-16\"?><note/>"u8], // BOM vs prolog conflict
            Encoding.UTF8.GetBytes("<note>&#4294967361;</note>"),                     // NCR uint32 wrap
            [.. "<note>"u8, 0x01, .. "</note>"u8],                                    // Raw C0
            Encoding.UTF8.GetBytes("<note>&#x1;</note>"),                             // XML 1.0 NCR C0
            Encoding.UTF8.GetBytes("<note>&#0;</note>"),                              // NCR NUL
        ];

        foreach (byte[] bad in badPayloads)
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
                XmlSerializer.Deserialize<AdversarialNote>(bad, AdversarialNoteContext.Default));

            var livePipe = new StepPipeReader(bad, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<AdversarialNote>(livePipe, AdversarialNoteContext.Default));

            var transportPipe = new StepPipeReader(bad, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeUtf8TransportAsync(transportPipe, typeof(AdversarialNote), AdversarialNoteContext.Default));
        }

        // String entry point with leading U+FEFF must reject fail-closed in source-gen just like reflection
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            XmlSerializer.Deserialize<AdversarialNote>("\uFEFF<note lang=\"fr\">ok</note>", AdversarialNoteContext.Default));
    }

    private static ReadOnlySequence<byte> BuildSequence(byte[] data, int chunkSize)
    {
        if (data.Length == 0) return ReadOnlySequence<byte>.Empty;
        Seg? first = null;
        Seg? last = null;
        for (int off = 0; off < data.Length; off += chunkSize)
        {
            int n = Math.Min(chunkSize, data.Length - off);
            var seg = new Seg(data.AsMemory(off, n));
            if (first is null) first = last = seg;
            else last = last!.Append(seg);
        }
        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private sealed class Seg : ReadOnlySequenceSegment<byte>
    {
        public Seg(ReadOnlyMemory<byte> mem) => Memory = mem;
        public Seg Append(Seg next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
            return next;
        }
    }

    private sealed class StepPipeReader(byte[] payload, int chunkSize) : PipeReader
    {
        private int _consumed;
        private int _exposed;
        private ReadOnlySequence<byte> _current;

        public override bool TryRead(out ReadResult result) { result = default; return false; }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_exposed < payload.Length)
                _exposed = Math.Min(payload.Length, _exposed + chunkSize);
            _current = BuildSlice(_consumed, _exposed);
            return ValueTask.FromResult(new ReadResult(_current, isCanceled: false, isCompleted: _exposed >= payload.Length));
        }

        public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
        {
            _ = examined;
            _consumed += (int)_current.Slice(0, consumed).Length;
        }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) { }

        private ReadOnlySequence<byte> BuildSlice(int start, int end)
        {
            int len = end - start;
            if (len <= 0) return ReadOnlySequence<byte>.Empty;
            Seg? first = null;
            Seg? last = null;
            for (int off = start; off < end; off += chunkSize)
            {
                int n = Math.Min(chunkSize, end - off);
                var seg = new Seg(payload.AsMemory(off, n));
                if (first is null) first = last = seg;
                else last = last!.Append(seg);
            }
            return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
        }
    }
}
