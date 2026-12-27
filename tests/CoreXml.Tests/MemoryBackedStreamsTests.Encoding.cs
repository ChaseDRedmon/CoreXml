using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Internal.Reader;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed partial class MemoryBackedStreamsTests
{
    [Test]
    public async Task Borrowed_decoder_drops_the_source_and_all_pending_input_between_reads()
    {
        WeakReference reference = await ReadAndLeaveDecodedOutput();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        reference.IsAlive.ShouldBeFalse();

        byte[] bytes = new byte[32];
        using var source = new MemoryStream(Encoding.Latin1.GetBytes("ok"));
        using var reader = XmlTranscodingReadStream.Borrow(source, Encoding.Latin1);
        reader.IsTransport.ShouldBeFalse();
        (await reader.ReadAsync(bytes)).ShouldBe(2);
        Encoding.UTF8.GetString(bytes, 0, 2).ShouldBe("ok");
        (await reader.ReadAsync(bytes)).ShouldBe(0);
        source.CanRead.ShouldBeTrue();
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async ValueTask<WeakReference> ReadAndLeaveDecodedOutput()
    {
        using var source = new MemoryStream(Encoding.Unicode.GetBytes("É" + new string('z', 2048)));
        using var reader = XmlTranscodingReadStream.Borrow(source, Encoding.Unicode, transport: true, explicitEndian: true);
        byte[] first = new byte[1];
        (await reader.ReadAsync(first)).ShouldBe(1);
        first[0].ShouldBe((byte)0xC3);
        return new WeakReference(source);
    }

    [Test]
    public async Task Borrowed_decoders_keep_independent_codecs_offsets_and_bom_rules()
    {
        using var source = new MemoryStream(Encoding.Latin1.GetBytes("café"));
        using var outer = XmlTranscodingReadStream.Borrow(source, Encoding.Latin1, transport: true);
        var bytes = new byte[32];
        (await outer.ReadAsync(bytes.AsMemory(0, 1))).ShouldBe(1);
        bytes[0].ShouldBe((byte)'c');

        for (int pass = 0; pass < 2; pass++)
        {
            using var broken = new MemoryStream([0x41, 0x42, 0xFF, 0x43]);
            using (var inner = XmlTranscodingReadStream.Borrow(broken, Encoding.ASCII, transport: true))
            {
                var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(async () => await inner.ReadExactlyAsync(bytes));
                error.Index.ShouldBe(2);
            }
            broken.CanRead.ShouldBeTrue();

            using var be = new MemoryStream([0xFE, 0xFF, 0x00, 0x78]);
            using (var conflict = XmlTranscodingReadStream.Borrow(be, Encoding.Unicode, transport: true, explicitEndian: true))
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await conflict.ReadExactlyAsync(bytes));
            be.Position = 0;
            using var automatic = XmlTranscodingReadStream.Borrow(be, Encoding.Unicode, transport: true);
            (await automatic.ReadAsync(bytes)).ShouldBe(1);
            bytes[0].ShouldBe((byte)'x');
            (await automatic.ReadAsync(bytes)).ShouldBe(0);
        }

        (await outer.ReadAsync(bytes)).ShouldBe(4);
        Encoding.UTF8.GetString(bytes, 0, 4).ShouldBe("afé");
        (await outer.ReadAsync(bytes)).ShouldBe(0);
    }
    [TestCase(16384)]
    [TestCase(37)]
    public async Task Decoded_reads_release_failed_and_oversized_tokens_between_documents(int size)
    {
        var options = new XmlSerializerOptions { DefaultBufferSize = size };
        static XmlTranscodingReadStream Input(string body) =>
            new(new BoundedChunkRecordingStream(Encoding.Latin1.GetBytes(body), 997), Encoding.Latin1, transport: true);
        foreach (int length in new[] { 21, 16 * 1024, 148 * 1024, 42 })
        {
            string text = new string('é', length) + " & fin";
            string escaped = new string('é', length) + " &amp; fin";
            using var invalid = Input($"<String>{escaped}</Broken>");
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(                () => Serializer.DeserializeAsync<string>(invalid, options).AsTask());

            using var limited = Input($"<String>{escaped}</String>");
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<string>(limited,
                new XmlSerializerOptions { DefaultBufferSize = size, MaxCharactersInDocument = 12 }).AsTask());

            using var valid = Input($"<String>{escaped}</String>");
            (await Serializer.DeserializeAsync<string>(valid, options)).ShouldBe(text);
        }
    }

    [Test]
    public async Task Decoded_reads_release_segments_after_a_single_oversized_markup_token()
    {
        // Text can be processed in prefixes. An unterminated comment stays
        // pending across segments until its terminator or the end of input.
        string prefix = "<String><!--" + new string('x', 150 * 1024);
        static XmlTranscodingReadStream Input(string body) =>
            new(new BoundedChunkRecordingStream(Encoding.Latin1.GetBytes(body), 997), Encoding.Latin1, transport: true);
        using var invalid = Input(prefix);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<string>(invalid).AsTask());
        using var valid = Input(prefix + "-->résumé</String>");
        (await Serializer.DeserializeAsync<string>(valid)).ShouldBe("résumé");
        using var next = Input("<String>ok</String>");
        (await Serializer.DeserializeAsync<string>(next)).ShouldBe("ok");
    }

    [Test]
    public async Task Decoded_reads_do_not_share_in_flight_segments_or_stale_eof()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var pipe = new Pipe();
        using var input = pipe.Reader.AsStream(leaveOpen: true);
        using var outer = new XmlTranscodingReadStream(input, Encoding.Latin1, transport: true);
        try
        {
            await pipe.Writer.WriteAsync(Encoding.Latin1.GetBytes("<String>dé"), timeout.Token);
            var first = Serializer.DeserializeAsync<string>(outer, cancellationToken: timeout.Token);
            first.IsCompleted.ShouldBeFalse();

            using var malformed = new BoundedChunkRecordingStream([.. "<String>"u8, 0xff], 1);
            using var ascii = new XmlTranscodingReadStream(malformed, Encoding.ASCII, transport: true);
            var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(                () => Serializer.DeserializeAsync<string>(ascii, cancellationToken: timeout.Token).AsTask());
            error.Index.ShouldBe(8);
            using var inner = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes("<String>π</String>"), 2);
            using var utf8 = new XmlTranscodingReadStream(inner, Encoding.UTF8, transport: true);
            (await Serializer.DeserializeAsync<string>(utf8, cancellationToken: timeout.Token)).ShouldBe("π");

            await pipe.Writer.WriteAsync("but</String>"u8.ToArray(), timeout.Token);
            first.IsCompleted.ShouldBeFalse();
            await pipe.Writer.CompleteAsync();
            (await first).ShouldBe("début");
            input.CanRead.ShouldBeTrue();
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
            await pipe.Reader.CompleteAsync();
        }
    }

    private static byte[] LegacyWire(string name, out P7BOrder expected, int spaces = 1)
    {
        bool windows = name.Contains("1252", StringComparison.Ordinal);
        string value = windows ? "€ café –" : "été ÿ";
        expected = new P7BOrder { Id = 7, Customer = value, Items = [value, "ok"] };
        string xml = $"<?xml version='1.0'{new string(' ', spaces)}encoding \n=\t'{name}' standalone='yes'?>" +
            $"<p7b-order xmlns='urn:p7b' id='7'><customer>{value}</customer><item>{value}</item><item>ok</item></p7b-order>";
        // Use literal Windows bytes independently of CodePagesEncodingProvider.
        return Encoding.Latin1.GetBytes(xml.Replace('€', '\u0080').Replace('–', '\u0096'));
    }
    [TestCase("ISO-8859-1",Xml10Edition.Fourth)]
    [TestCase("LaTiN1",Xml10Edition.Fifth)]
    [TestCase("WINDOWS-1252",Xml10Edition.Fifth)]
    [TestCase("Cp1252",Xml10Edition.Fourth)]
    public async Task Optional_byte_decoders_agree_across_stream_and_pipe_routes(string name, Xml10Edition edition)
    {
        byte[] data = LegacyWire(name, out var expected);
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true, XmlEdition = edition };
        var context = new P7BOrderContext(new XmlSerializerOptions(options));
        var info = context.GetTypeInfo(typeof(P7BOrder))!;
        using (var stream = new MemoryStream(data))
            AssertOrderEqual(expected, Serializer.Deserialize<P7BOrder>(stream, options));
        AssertOrderEqual(expected, Serializer.Deserialize<P7BOrder>(data, context));
        using (var stream = new MemoryStream(data, 0, data.Length, false, true))
        {
            AssertOrderEqual(expected, await Serializer.DeserializeAsync<P7BOrder>(stream, context));
            stream.CanRead.ShouldBeTrue();
            stream.Position.ShouldBe(stream.Length);
        }
        foreach (int chunk in new[] { 1, 7, 128 })
        {
            using var reflection = new BoundedChunkRecordingStream(data, chunk);
            AssertOrderEqual(expected, await Serializer.DeserializeAsync<P7BOrder>(reflection, options));
            using var generated = new BoundedChunkRecordingStream(data, chunk);
            AssertOrderEqual(expected, await Serializer.DeserializeAsync<P7BOrder>(generated, context));
            using var metadata = new BoundedChunkRecordingStream(data, chunk);
            AssertOrderEqual(expected, (P7BOrder?)await Serializer.DeserializeAsync(metadata, context.Options, info));

            var sequence = BuildSegmentedSequence(data, [chunk], includeEmptySegments: true, slicePrefix: 1, sliceSuffix: 2);
            for (int route = 0; route < 3; route++)
            {
                var reader = PipeReader.Create(sequence);
                try
                {
                    P7BOrder? received = route switch
                    {
                        0 => await Serializer.DeserializeAsync<P7BOrder>(reader, options),
                        1 => await Serializer.DeserializeAsync<P7BOrder>(reader, context),
                        _ => (P7BOrder?)await Serializer.DeserializeAsync(reader, context.Options, info)
                    };
                    AssertOrderEqual(expected, received);
                    ReadResult tail = await reader.ReadAsync();
                    (tail.IsCompleted && tail.Buffer.IsEmpty).ShouldBeTrue();
                    reader.AdvanceTo(tail.Buffer.End);
                }
                finally { await reader.CompleteAsync(); }
            }
        }

        using var disabled = new BoundedChunkRecordingStream(data, 1);
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await Serializer.DeserializeAsync<P7BOrder>(disabled));
        error.Message.ShouldContain("supports only UTF-8 and UTF-16",Shouldly.Case.Sensitive);
        using var sync = new MemoryStream(data);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<P7BOrder>(sync)).Message.ShouldStartWith(error.Message,Shouldly.Case.Sensitive);
        var rejected = PipeReader.Create(BuildSegmentedSequence(data, [1]));
        try
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<P7BOrder>(rejected, P7BOrderContext.Default));
        }
        finally { await rejected.CompleteAsync(); }
    }
    [TestCase("utf8")]
    [TestCase("US-ASCII")]
    [TestCase("ASCII")]
    [TestCase("iso_8859-1")]
    [TestCase("shift_jis")]
    public async Task Byte_declarations_reject_out_of_profile_names_even_for_ASCII_documents(string encoding)
    {
        byte[] data = Encoding.ASCII.GetBytes($"<?xml version='1.0' encoding='{encoding}'?><String>ok</String>");
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
        {
            var reader = new Utf8XmlReader(data);
            while (reader.Read()) { }
        });
        foreach (bool optIn in new[] { true, false })
        {
            var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = optIn };
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<string>(data, options));
            using var stream = new BoundedChunkRecordingStream(data, 1);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync<string>(stream, options));
            using var typed = new BoundedChunkRecordingStream(data, 1);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync(typed, typeof(string), options));
            var pipe = PipeReader.Create(BuildSegmentedSequence(data, [1], includeEmptySegments: true));
            try
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync<string>(pipe, options));
            }
            finally { await pipe.CompleteAsync(); }
        }
    }
    [TestCase("0000FEFF")]
    [TestCase("FFFE0000")]
    [TestCase("FEFF0000")]
    [TestCase("0000FFFE")]
    [TestCase("0000003C")]
    [TestCase("3C000000")]
    [TestCase("00003C00")]
    [TestCase("003C0000")]
    [TestCase("4C6FA794")]
    public async Task Unsupported_XML_signatures_are_diagnosed_before_payload_decoding(string prefix)
    {
        byte[] data = [.. Convert.FromHexString(prefix), .. "<String>0</String>"u8];
        var options = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true };
        const string message = "Unsupported XML byte signature/order.";
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() =>
        {
            var reader = new Utf8XmlReader(BuildSegmentedSequence(data, [1]));
            while (reader.Read()) { }
        }).Message.ShouldBe(message);
        using var sync = new MemoryStream(data);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() =>
            Serializer.Deserialize<string>(sync, options)).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        using var stream = new BoundedChunkRecordingStream(data, 1);
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
            await Serializer.DeserializeAsync(stream, typeof(string), options))).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        var pipe = PipeReader.Create(BuildSegmentedSequence(data, [1], includeEmptySegments: true));
        try
        {
            (await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () =>
                await Serializer.DeserializeAsync<string>(pipe, options))).Message.ShouldContain(message,Shouldly.Case.Sensitive);
        }
        finally { await pipe.CompleteAsync(); }
    }
    [TestCase("ISO-8859-1")]
    [TestCase("windows-1252")]
    public async Task Optional_byte_decoders_count_original_declaration_and_decoded_characters(string label)
    {
        byte[] data = LegacyWire(label, out var expected, spaces: 8193);
        var atLimit = new XmlSerializerOptions { AllowLatin1AndWindows1252 = true, MaxCharactersInDocument = data.Length };
        var over = new XmlSerializerOptions(atLimit) { MaxCharactersInDocument = data.Length - 1 };
        using var exact = new BoundedChunkRecordingStream(data, 157);
        AssertOrderEqual(expected, await Serializer.DeserializeAsync<P7BOrder>(exact, atLimit));
        AssertOrderEqual(expected, Serializer.Deserialize<P7BOrder>(data, atLimit));
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => Serializer.Deserialize<P7BOrder>(data, over));
        using var tooLarge = new BoundedChunkRecordingStream(data, 157);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync<P7BOrder>(tooLarge, over));
        var reader = PipeReader.Create(BuildSegmentedSequence(data, [173]));
        try
        {
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync<P7BOrder>(reader, over));
        }
        finally { await reader.CompleteAsync(); }
    }

    [Test]
    public async Task Live_pipe_handles_a_split_declaration_without_losing_bytes()
    {
        byte[] data = LegacyWire("cp1252", out var expected);
        var pipe = new Pipe(new PipeOptions(readerScheduler: PipeScheduler.Inline, writerScheduler: PipeScheduler.Inline));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var read = Serializer.DeserializeAsync<P7BOrder>(pipe.Reader,
                new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }, timeout.Token);
            for (int i = 0; i < data.Length; i++)
                await pipe.Writer.WriteAsync(data.AsMemory(i, 1), timeout.Token);
            await pipe.Writer.CompleteAsync();
            AssertOrderEqual(expected, await read);
        }
        finally { await pipe.Reader.CompleteAsync(); }
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Transport_transcoding_preserves_split_surrogates_and_validates_physical_order(bool bigEndian)
    {
        string value = new string('a', 2046) + "😀ø";
        Encoding encoding = bigEndian ? Encoding.BigEndianUnicode : Encoding.Unicode;
        byte[] data = [.. encoding.GetPreamble(), .. encoding.GetBytes(value)];
        foreach (int chunk in new[] { 1, 3, 4096 })
        {
            using var source = new BoundedChunkRecordingStream(data, chunk);
            using var decoded = new XmlTranscodingReadStream(source, Encoding.Latin1, transport: true);
            using var result = new MemoryStream();
            byte[] buffer = new byte[3];
            int count;
            while ((count = await decoded.ReadAsync(buffer)) != 0) result.Write(buffer, 0, count);
            result.ToArray().ShouldBe(Encoding.UTF8.GetBytes(value));
            source.MaxObservedBufferSize.ShouldBeInRange(1,4096);
        }
        using var mismatch = new MemoryStream(data);
        using var invalid = new XmlTranscodingReadStream(mismatch,
            bigEndian ? XmlTranscodingReadStream.Utf16Le : XmlTranscodingReadStream.Utf16Be, transport: true, explicitEndian: true);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await invalid.ReadExactlyAsync(new byte[8]));
    }
    [TestCase(1)]
    [TestCase(4096)]
    public async Task Transport_reports_offsets_without_the_BOM_across_decoder_blocks(int chunk)
    {
        byte[] broken = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(new string('x', 4094)), 0x00, 0xD8, 0x41, 0x00];
        using var source = new BoundedChunkRecordingStream(broken, chunk);
        using var decoded = new XmlTranscodingReadStream(source, Encoding.Latin1, transport: true);
        var error = await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(() => decoded.CopyToAsync(Stream.Null));
        // .NET reports a high surrogate failure relative to the next code unit.
        // Compare chunked offsets with the strict contiguous payload after its BOM.
        var oracle = ShouldlyTestExtensions.ShouldThrowExact<DecoderFallbackException>(() =>
            new UnicodeEncoding(false, false, true).GetString(broken.AsSpan(2)));
        error.Index.ShouldBe(oracle.Index);
        error.BytesUnknown.ShouldBe(oracle.BytesUnknown);
    }

    [Test]
    public async Task Transport_supplies_text_to_scalar_object_and_enumeration_routes_without_rewriting_the_declaration()
    {
        const string preamble = "<?xml version='1.0' encoding='ISO-8859-1'?>";
        const string value = "€ö";
        static XmlTranscodingReadStream Input(string xml) => new(new BoundedChunkRecordingStream(
            Encoding.Latin1.GetBytes((preamble + xml).Replace('€', '\u0080')), 1),
            XmlTranscodingReadStream.Windows1252, transport: true);
        using var scalar = Input($"<String>{value}</String>");
        (await Serializer.DeserializeAsync<string>(scalar)).ShouldBe(value);
        using var order = Input($"<p7b-order xmlns='urn:p7b'><customer>{value}</customer></p7b-order>");
        (await Serializer.DeserializeAsync<P7BOrder>(order, P7BOrderContext.Default))?.Customer.ShouldBe(value);
        using var list = Input($"<List><Item>{value}</Item></List>");
        var actual = new List<string?>();
        await foreach (var item in Serializer.DeserializeAsyncEnumerable<string>(list)) actual.Add(item);
        actual.ShouldHaveSingleItem().ShouldBe(value);
        using var bad = Input("<?xml version='1.0'?><String/>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync<string>(bad));
    }
    [TestCase("unmarked")]
    [TestCase("double-utf8")]
    [TestCase("double-utf16")]
    public async Task Transport_output_cannot_trigger_a_second_signature_probe(string prefix)
    {
        XmlTranscodingReadStream Input(string body)
        {
            string xml = "<?xml version='1.0'?>" + body;
            byte[] data = prefix switch
            {
                "double-utf8" => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(xml)],
                "double-utf16" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)],
                _ => Encoding.Unicode.GetBytes(xml)
            };
            return new XmlTranscodingReadStream(new BoundedChunkRecordingStream(data, 1), Encoding.Latin1, transport: true);
        }

        using var scalar = Input("<String>ok</String>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync<string>(scalar));
        using var typed = Input("<String>ok</String>");
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync(typed, typeof(string)));
        using var list = Input("<List><Item>ok</Item></List>");
        await using var iterator = Serializer.DeserializeAsyncEnumerable<string>(list).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await iterator.MoveNextAsync());
    }
    [TestCase(65001)]
    [TestCase(1200)]
    [TestCase(1201)]
    public async Task Character_limit_excludes_the_physical_signature(int codePage)
    {
        const string xml = "<String>Ä😀</String>";
        var encoding = Encoding.GetEncoding(codePage);
        byte[] data = [.. encoding.GetPreamble(), .. encoding.GetBytes(xml)];
        var exact = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length };
        var over = new XmlSerializerOptions { MaxCharactersInDocument = xml.Length - 1 };
        Serializer.Deserialize<string>(data, exact).ShouldBe("Ä😀");
        using var stream = new BoundedChunkRecordingStream(data, 1);
        (await Serializer.DeserializeAsync(stream, typeof(string), exact)).ShouldBe("Ä😀");
        var reader = PipeReader.Create(BuildSegmentedSequence(data, [1]));
        try { (await Serializer.DeserializeAsync<string>(reader, exact)).ShouldBe("Ä😀"); }
        finally { await reader.CompleteAsync(); }
        using var tooLong = new BoundedChunkRecordingStream(data, 1);
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(async () => await Serializer.DeserializeAsync(tooLong, typeof(string), over));
    }

    [Test]
    public async Task Canceled_pipe_leaves_unread_bytes_available_to_the_next_reader()
    {
        byte[] data = LegacyWire("cp1252", out _);
        var pipe = new Pipe();
        try
        {
            await pipe.Writer.WriteAsync(data);
            pipe.Reader.CancelPendingRead();
            await Should.ThrowAsync<OperationCanceledException>(async () =>
                await Serializer.DeserializeAsync<P7BOrder>(pipe.Reader));
            pipe.Reader.TryRead(out ReadResult next).ShouldBeTrue();
            next.Buffer.Length.ShouldBe(data.Length);
            pipe.Reader.AdvanceTo(next.Buffer.End);
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
            await pipe.Reader.CompleteAsync();
        }
    }
    [TestCase(20127,"6162636480",4)]
    [TestCase(1200,"6100620063",4)]
    [TestCase(1201,"00610062D800",4)]
    [TestCase(65001,"61626364C1",4)]
    public async Task Transport_uses_exception_fallback_even_with_lenient_input_codecs(int codePage, string hex, int offset)
    {
        using var input = new BoundedChunkRecordingStream(Convert.FromHexString(hex), 1);
        using var decoder = new XmlTranscodingReadStream(input, Encoding.GetEncoding(codePage), transport: true);
        var failure = await ShouldlyTestExtensions.ShouldThrowExactAsync<DecoderFallbackException>(() => decoder.CopyToAsync(Stream.Null));
        failure.Index.ShouldBe(offset);
    }

    [Test]
    public async Task Transport_honors_cancellation_pending_or_buffered_and_borrows_input()
    {
        using var source = new MemoryStream(Encoding.Latin1.GetBytes("123456789ÿ"));
        using var canceled = new CancellationTokenSource();
        var decoded = new XmlTranscodingReadStream(source, Encoding.Latin1, transport: true);
        byte[] bytes = new byte[2];
        (await decoded.ReadAsync(bytes)).ShouldBe(2);
        await canceled.CancelAsync();
        await Should.ThrowAsync<OperationCanceledException>(async () => await decoded.ReadExactlyAsync(bytes, canceled.Token));
        decoded.Dispose();
        source.CanRead.ShouldBeTrue();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ObjectDisposedException>(async () => await decoded.ReadExactlyAsync(bytes));

        var pipe = new Pipe();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await pipe.Writer.WriteAsync("<?xml version='1.0' encoding='latin1'?><String>"u8.ToArray());
            var pending = Serializer.DeserializeAsync<string>(pipe.Reader,
                new XmlSerializerOptions { AllowLatin1AndWindows1252 = true }, cancellation.Token);
            pending.IsCompleted.ShouldBeFalse();
            await cancellation.CancelAsync();
            await Should.ThrowAsync<OperationCanceledException>(async () => await pending);
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
            await pipe.Reader.CompleteAsync();
        }
    }
}
