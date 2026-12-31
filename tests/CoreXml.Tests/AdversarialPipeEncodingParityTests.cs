using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Dom;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

[TestFixture]
public sealed class AdversarialPipeEncodingParityTests
{
    [XmlRoot("note")]
    public sealed class NoteModel
    {
        [XmlAttribute("lang")]
        public string? Lang { get; set; }

        [XmlText]
        public string? Body { get; set; }
    }

    [XmlRoot("a")]
    public sealed class BoxModel
    {
        [XmlAttribute("v")]
        public string? Attr { get; set; }

        [XmlText]
        public string? Value { get; set; }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task Utf32LeBomCollision_SplitAt1_2_3Bytes_WaitsFor4BytesAndRejectsWithoutUtf16Misclassification(int chunkSize)
    {
        // UTF-32 LE BOM (FF FE 00 00) followed by UTF-32 LE "<a/>"
        byte[] utf32Le = [0xFF, 0xFE, 0x00, 0x00, (byte)'<', 0, 0, 0, (byte)'a', 0, 0, 0, (byte)'/', 0, 0, 0, (byte)'>', 0, 0, 0];

        // 1. Live PipeReader under default options MUST wait for >= 4 bytes before classifying and reject cleanly.
        var livePipe = new StepChunkedPipeReader(utf32Le, chunkSize);
        var ex = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<BoxModel>(livePipe));
        ex.Message.ShouldContain("Unsupported XML byte signature/order", Case.Sensitive);
        livePipe.ReadCalls.ShouldBeGreaterThanOrEqualTo((4 + chunkSize - 1) / chunkSize);
        livePipe.HasUnadvancedRead.ShouldBeFalse();

        // 2. Completed multi-segment PipeReader & contiguous span match.
        var completedPipe = new CompletedMultiSegmentPipeReader(utf32Le, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<BoxModel>(completedPipe));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BoxModel>(utf32Le));

        // 3. Utf8XmlReader waits for 4 bytes on partial UTF-32 LE BOM prefixes (never misclassifying 2 bytes as UTF-16 LE)
        //    and rejects UTF-32 LE BOM with NotSupportedException on contiguous and multi-segment inputs.
        var partialReader = new Utf8XmlReader(utf32Le.AsSpan(0, chunkSize), isFinalBlock: false);
        partialReader.Read().ShouldBeFalse();

        var spanEx = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => DrainUtf8Reader(utf32Le));
        spanEx.Message.ShouldContain("Unsupported XML byte signature/order", Case.Sensitive);
        var seqEx = ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => DrainUtf8Reader(BuildSequence(utf32Le, chunkSize)));
        seqEx.Message.ShouldContain("Unsupported XML byte signature/order", Case.Sensitive);

        // 4. Even with AllowAdditionalEncodings = true, UTF-32 LE BOM is handled cleanly without UTF-16 LE misclassification.
        var addEncOpts = new XmlSerializerOptions { AllowAdditionalEncodings = true };
        var liveAddEnc = new StepChunkedPipeReader(utf32Le, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<BoxModel>(liveAddEnc, addEncOpts));
        liveAddEnc.HasUnadvancedRead.ShouldBeFalse();
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task DoubleUtf8Bom_SplitAt1_2_3Bytes_RejectedAcrossReaderAndSerializer(int chunkSize)
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, 0xEF, 0xBB, 0xBF, .. "<a/>"u8];

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DrainUtf8Reader(payload));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DrainUtf8Reader(BuildSequence(payload, chunkSize)));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BoxModel>(payload));

        var livePipe = new StepChunkedPipeReader(payload, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<BoxModel>(livePipe));
        livePipe.HasUnadvancedRead.ShouldBeFalse();

        var completedPipe = new CompletedMultiSegmentPipeReader(payload, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<BoxModel>(completedPipe));

        var transportPipe = new StepChunkedPipeReader(payload, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeUtf8TransportAsync(transportPipe, typeof(BoxModel)));
        transportPipe.HasUnadvancedRead.ShouldBeFalse();
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task InteriorUfeff_PrologWhitespace_ElementName_And_AttributeName_EnforceEditionAndNoStrippingRules(int chunkSize)
    {
        // 1. Prolog whitespace U+FEFF rejected in BOTH 4th and 5th Edition
        byte[] prologUfeff = [(byte)' ', 0xEF, 0xBB, 0xBF, .. "<a/>"u8];
        foreach (Xml10Edition ed in new[] { Xml10Edition.Fifth, Xml10Edition.Fourth })
        {
            var opts = new XmlSerializerOptions { XmlEdition = ed };
            var livePipe = new StepChunkedPipeReader(prologUfeff, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<BoxModel>(livePipe, opts));
            livePipe.HasUnadvancedRead.ShouldBeFalse();
        }

        // 2. Interior U+FEFF in element/attribute name: rejected in 4th Edition, preserved literally (never stripped!) in 5th Edition
        byte[] elemNameUfeff = [.. "<a"u8, 0xEF, 0xBB, 0xBF, .. "b/>"u8];
        byte[] attrNameUfeff = [.. "<a x"u8, 0xEF, 0xBB, 0xBF, .. "y=\"1\"/>"u8];

        var fourthOpts = new Utf8XmlReaderOptions { Edition = Xml10Edition.Fourth };
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DrainUtf8Reader(BuildSequence(elemNameUfeff, chunkSize), fourthOpts));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DrainUtf8Reader(BuildSequence(attrNameUfeff, chunkSize), fourthOpts));

        var fifthReader = new Utf8XmlReader(BuildSequence(elemNameUfeff, chunkSize));
        fifthReader.Read().ShouldBeTrue();
        fifthReader.GetName().ShouldBe("a\uFEFFb"); // Preserved literally, never stripped to "ab"
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task AdversarialUtf8ByteSequences_Overlong_Cesu8Surrogates_And_AboveMaxUnicode_RejectedAcross1_2_3ByteSplits(int chunkSize)
    {
        byte[][] payloads =
        [
            [0xC0, 0xBC, .. "a/>"u8],                                  // Overlong '<'
            [.. "<a>"u8, 0xC0, 0x80, .. "</a>"u8],                     // Overlong NUL in text
            [.. "<a v=\""u8, 0xC0, 0x80, .. "\"/>"u8],                 // Overlong NUL in attribute
            [.. "<a>"u8, 0xED, 0xA0, 0x80, .. "</a>"u8],               // CESU-8 lone high surrogate in text
            [.. "<a v=\""u8, 0xED, 0xBF, 0xBF, .. "\"/>"u8],           // CESU-8 lone low surrogate in attribute
            [.. "<a>"u8, 0xF4, 0x90, 0x80, 0x80, .. "</a>"u8],         // Code point > U+10FFFF in text
            [.. "<a v=\""u8, 0xF4, 0x90, 0x80, 0x80, .. "\"/>"u8],     // Code point > U+10FFFF in attribute
        ];

        foreach (byte[] payload in payloads)
        {
            ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DrainUtf8Reader(BuildSequence(payload, chunkSize)));
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BoxModel>(payload));

            var livePipe = new StepChunkedPipeReader(payload, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<BoxModel>(livePipe));
            livePipe.HasUnadvancedRead.ShouldBeFalse();

            var completedPipe = new CompletedMultiSegmentPipeReader(payload, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<BoxModel>(completedPipe));
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task Utf8BomVsXmlPrologConflict_SplitAt1_2_3Bytes_RejectedAcrossAllModes(int chunkSize)
    {
        byte[] conflict = [0xEF, 0xBB, 0xBF, .. "<?xml version=\"1.0\" encoding=\"UTF-16\"?><a/>"u8];

        foreach (XmlSerializerOptions opts in new[]
        {
            new XmlSerializerOptions(),
            new XmlSerializerOptions { AllowLatin1AndWindows1252 = true, AllowAdditionalEncodings = true },
        })
        {
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BoxModel>(conflict, opts));

            var livePipe = new StepChunkedPipeReader(conflict, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<BoxModel>(livePipe, opts));
            livePipe.HasUnadvancedRead.ShouldBeFalse();

            var transportPipe = new StepChunkedPipeReader(conflict, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeUtf8TransportAsync(transportPipe, typeof(BoxModel), opts));
            transportPipe.HasUnadvancedRead.ShouldBeFalse();
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task NcrOverflow_Uint32WrapAround_HexOverflow_And_Signed_RejectedAcross1_2_3ByteSplits(int chunkSize)
    {
        string[] badRefs =
        [
            "&#4294967361;",            // 2^32 + 65 -> would wrap to 'A' if 32-bit overflowed
            "&#x100000041;",            // hex 32-bit wrap
            "&#x110000;",               // 1 past U+10FFFF
            "&#-65;",                   // signed negative
            "&#18446744073709551681;",  // 2^64 + 65
        ];

        foreach (string ncr in badRefs)
        {
            foreach (string xml in new[] { $"<a>{ncr}</a>", $"<a v=\"{ncr}\"/>" })
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(xml);
                ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => DrainUtf8Reader(BuildSequence(utf8, chunkSize)));
                ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BoxModel>(utf8));

                var livePipe = new StepChunkedPipeReader(utf8, chunkSize);
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                    await XmlSerializer.DeserializeAsync<BoxModel>(livePipe));
                livePipe.HasUnadvancedRead.ShouldBeFalse();
            }
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task NcrLeadingZeroPadding_256And2500Zeros_And_DocumentQuotaCap_ParityAcrossAllEngines(int chunkSize)
    {
        foreach (int zeroCount in new[] { 256, 2500 })
        {
            string xml = $"<a v=\"&#{new string('0', zeroCount)}66;\">&#{new string('0', zeroCount)}65;</a>";
            byte[] utf8 = Encoding.UTF8.GetBytes(xml);

            BoxModel? spanModel = XmlSerializer.Deserialize<BoxModel>(utf8);
            spanModel.ShouldNotBeNull();
            spanModel!.Value.ShouldBe("A");
            spanModel.Attr.ShouldBe("B");

            var completedPipe = new CompletedMultiSegmentPipeReader(utf8, chunkSize);
            BoxModel? completedModel = await XmlSerializer.DeserializeAsync<BoxModel>(completedPipe);
            completedModel!.Value.ShouldBe("A");
            completedModel.Attr.ShouldBe("B");

            var livePipe = new StepChunkedPipeReader(utf8, chunkSize);
            BoxModel? liveModel = await XmlSerializer.DeserializeAsync<BoxModel>(livePipe);
            liveModel!.Value.ShouldBe("A");
            liveModel.Attr.ShouldBe("B");
            livePipe.HasUnadvancedRead.ShouldBeFalse();

            var transportPipe = new StepChunkedPipeReader(utf8, chunkSize);
            var transportModel = (BoxModel?)await XmlSerializer.DeserializeUtf8TransportAsync(transportPipe, typeof(BoxModel));
            transportModel!.Value.ShouldBe("A");
            transportModel.Attr.ShouldBe("B");
            transportPipe.HasUnadvancedRead.ShouldBeFalse();
        }

        // MaxCharactersInDocument still rejects oversized zero-padded NCRs fail-closed!
        byte[] overCap = Encoding.UTF8.GetBytes($"<a>&#{new string('0', 256)}65;</a>");
        var cappedOpts = new XmlSerializerOptions { MaxCharactersInDocument = 128 };
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<BoxModel>(overCap, cappedOpts));

        var liveCapped = new StepChunkedPipeReader(overCap, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<BoxModel>(liveCapped, cappedOpts));
        liveCapped.HasUnadvancedRead.ShouldBeFalse();
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public async Task Xml10ControlRejection_And_Xml11Isolation_Across1_2_3ByteSplits(int chunkSize)
    {
        byte[][] xml10Rejected =
        [
            [.. "<a>"u8, 0x01, .. "</a>"u8],
            "<a>&#x1;</a>"u8.ToArray(),
            "<a>&#0;</a>"u8.ToArray(),
            "<a v=\"&#x1;\"/>"u8.ToArray(),
        ];

        foreach (byte[] bad in xml10Rejected)
        {
            var livePipe = new StepChunkedPipeReader(bad, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<BoxModel>(livePipe));
            livePipe.HasUnadvancedRead.ShouldBeFalse();
        }

        // XML 1.1 opt-in: accepts &#x1; in text and attribute across 1/2/3-byte splits, while still rejecting raw 0x01 and &#0;
        var xml11Opts = new XmlSerializerOptions { XmlVersion = XmlVersion.Xml11 };
        byte[] validXml11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><a v=\"&#x1;\">&#x1;</a>");
        var live11 = new StepChunkedPipeReader(validXml11, chunkSize);
        BoxModel? ok11 = await XmlSerializer.DeserializeAsync<BoxModel>(live11, xml11Opts);
        ok11.ShouldNotBeNull();
        ok11!.Value.ShouldBe("\u0001");
        ok11.Attr.ShouldBe("\u0001");
        live11.HasUnadvancedRead.ShouldBeFalse();

        byte[] rawC0InXml11 = [.. "<?xml version=\"1.1\"?><a>"u8, 0x01, .. "</a>"u8];
        byte[] nulNcrInXml11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><a>&#0;</a>");
        foreach (byte[] bad11 in new[] { rawC0InXml11, nulNcrInXml11 })
        {
            var liveBad11 = new StepChunkedPipeReader(bad11, chunkSize);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await XmlSerializer.DeserializeAsync<BoxModel>(liveBad11, xml11Opts));
            liveBad11.HasUnadvancedRead.ShouldBeFalse();
        }
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(5)]
    [TestCase(7)]
    public async Task ValidUtf8Bom_2Byte_3Byte_4ByteUtf8_SplitAt1_2_3_5_7Bytes_MatchesSpan_And_StringLeadingUfeffRejects(int chunkSize)
    {
        // Leading UTF-8 BOM + 2-byte (é), 3-byte (中), 4-byte (🧬)
        const string xmlText = "<note lang=\"fr\">café 中 🧬</note>";
        byte[] xmlBytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(xmlText)];

        NoteModel? spanModel = XmlSerializer.Deserialize<NoteModel>(xmlBytes);
        spanModel.ShouldNotBeNull();
        spanModel!.Lang.ShouldBe("fr");
        spanModel.Body.ShouldBe("café 中 🧬");

        var livePipe = new StepChunkedPipeReader(xmlBytes, chunkSize);
        NoteModel? liveModel = await XmlSerializer.DeserializeAsync<NoteModel>(livePipe);
        liveModel!.Lang.ShouldBe("fr");
        liveModel.Body.ShouldBe("café 中 🧬");
        livePipe.HasUnadvancedRead.ShouldBeFalse();

        var completedPipe = new CompletedMultiSegmentPipeReader(xmlBytes, chunkSize);
        NoteModel? completedModel = await XmlSerializer.DeserializeAsync<NoteModel>(completedPipe);
        completedModel!.Lang.ShouldBe("fr");
        completedModel.Body.ShouldBe("café 中 🧬");

        // Tight MaxCharactersInDocument exact UTF-16 code-unit accounting (🧬 is 2 UTF-16 chars)
        int exactChars = xmlText.Length;
        var exactOpts = new XmlSerializerOptions { MaxCharactersInDocument = exactChars };
        var liveExact = new StepChunkedPipeReader(xmlBytes, chunkSize);
        NoteModel? exactModel = await XmlSerializer.DeserializeAsync<NoteModel>(liveExact, exactOpts);
        exactModel!.Body.ShouldBe("café 中 🧬");

        var tooTightOpts = new XmlSerializerOptions { MaxCharactersInDocument = exactChars - 1 };
        var liveTooTight = new StepChunkedPipeReader(xmlBytes, chunkSize);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await XmlSerializer.DeserializeAsync<NoteModel>(liveTooTight, tooTightOpts));

        // String entry point with leading U+FEFF MUST reject fail-closed (no silent stripping on string)
        string withLeadingUfeff = "\uFEFF" + xmlText;
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => XmlSerializer.Deserialize<NoteModel>(withLeadingUfeff));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlDocument.Parse(withLeadingUfeff));
    }

    private static void DrainUtf8Reader(ReadOnlySpan<byte> utf8, Utf8XmlReaderOptions options = default)
    {
        var reader = new Utf8XmlReader(utf8, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read()) { }
    }

    private static void DrainUtf8Reader(ReadOnlySequence<byte> seq, Utf8XmlReaderOptions options = default)
    {
        var reader = new Utf8XmlReader(seq, isFinalBlock: true, new Utf8XmlReaderState(options));
        while (reader.Read()) { }
    }

    private static ReadOnlySequence<byte> BuildSequence(byte[] data, int chunkSize)
    {
        if (data.Length == 0) return ReadOnlySequence<byte>.Empty;
        ChunkSegment? first = null;
        ChunkSegment? last = null;
        for (int offset = 0; offset < data.Length; offset += chunkSize)
        {
            int len = Math.Min(chunkSize, data.Length - offset);
            var seg = new ChunkSegment(data.AsMemory(offset, len));
            if (first is null) first = last = seg;
            else last = last!.Append(seg);
        }
        return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
    }

    private sealed class ChunkSegment : ReadOnlySequenceSegment<byte>
    {
        public ChunkSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ChunkSegment Append(ChunkSegment next)
        {
            next.RunningIndex = RunningIndex + Memory.Length;
            Next = next;
            return next;
        }
    }

    /// <summary>
    /// Deterministic live PipeReader exposing strictly <paramref name="chunkSize"/> new bytes per ReadAsync call
    /// with <c>isCompleted: false</c> until EOF, building genuine multi-segment sequences and verifying every read is advanced.
    /// </summary>
    private sealed class StepChunkedPipeReader(byte[] payload, int chunkSize) : PipeReader
    {
        private int _consumed;
        private int _exposed;
        private ReadOnlySequence<byte> _current;
        private bool _readOutstanding;

        public int ReadCalls { get; private set; }
        public bool HasUnadvancedRead => _readOutstanding;

        public override bool TryRead(out ReadResult result)
        {
            result = default;
            return false;
        }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_readOutstanding)
                throw new InvalidOperationException("Previous ReadAsync result was not advanced.");

            ReadCalls++;
            if (_exposed < payload.Length)
                _exposed = Math.Min(payload.Length, _exposed + chunkSize);

            _current = BuildSliceSequence(_consumed, _exposed);
            _readOutstanding = true;
            bool completed = _exposed >= payload.Length;
            return ValueTask.FromResult(new ReadResult(_current, isCanceled: false, isCompleted: completed));
        }

        public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);

        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
        {
            _ = examined;
            if (!_readOutstanding)
                throw new InvalidOperationException("AdvanceTo called without an active read.");
            long advanced = _current.Slice(0, consumed).Length;
            _consumed += (int)advanced;
            _readOutstanding = false;
        }

        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) => _readOutstanding = false;

        private ReadOnlySequence<byte> BuildSliceSequence(int start, int end)
        {
            int len = end - start;
            if (len <= 0) return ReadOnlySequence<byte>.Empty;
            ChunkSegment? first = null;
            ChunkSegment? last = null;
            for (int off = start; off < end; off += chunkSize)
            {
                int n = Math.Min(chunkSize, end - off);
                var seg = new ChunkSegment(payload.AsMemory(off, n));
                if (first is null) first = last = seg;
                else last = last!.Append(seg);
            }
            return new ReadOnlySequence<byte>(first!, 0, last!, last!.Memory.Length);
        }
    }

    private sealed class CompletedMultiSegmentPipeReader(byte[] payload, int chunkSize) : PipeReader
    {
        private ReadOnlySequence<byte> _remaining = BuildSequence(payload, chunkSize);

        public override bool TryRead(out ReadResult result)
        {
            result = new ReadResult(_remaining, isCanceled: false, isCompleted: true);
            return true;
        }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new ReadResult(_remaining, isCanceled: false, isCompleted: true));
        }

        public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);
        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
        {
            _ = examined;
            _remaining = _remaining.Slice(consumed);
        }
        public override void CancelPendingRead() { }
        public override void Complete(Exception? exception = null) => _remaining = ReadOnlySequence<byte>.Empty;
    }
}
