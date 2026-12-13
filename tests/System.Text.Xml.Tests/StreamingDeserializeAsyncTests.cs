using System.Buffers;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using S = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class StreamingDeserializeAsyncTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StreamingDeserializer_explicit_root_metadata_stays_out_of_shared_plans(bool explicitFirst)
    {
        var options = new XmlSerializerOptions();
        object? shared = null;
        for (int i = 0; i < 6; i++)
        {
            if ((i % 2 == 0) == explicitFirst)
            {
                var expected = new StreamReadItem { Sku = i + 7 };
                var info = new XmlTypeInfo(typeof(StreamReadItem), "Alternate", () => expected, []);
                using var input = new ChunkedReadStream("<Alternate/>"u8.ToArray(), 2);
                Assert.Same(expected, await S.DeserializeAsync(input, options, info));
                if (shared is null)
                    Assert.False(options.StreamingReadPlans.ContainsKey(typeof(StreamReadItem)));
            }
            else
            {
                using var input = new ChunkedReadStream("<StreamReadItem><Sku>42</Sku></StreamReadItem>"u8.ToArray(), 3);
                var value = await S.DeserializeAsync<StreamReadItem>(input, options);
                Assert.Equal(42, value?.Sku);
                shared ??= options.StreamingReadPlans[typeof(StreamReadItem)];
            }

            if (shared is not null)
                Assert.Same(shared, options.StreamingReadPlans[typeof(StreamReadItem)]);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    [InlineData(16 * 1024)]
    public async Task StreamingDeserializer_matches_multibyte_names_across_repeated_reads(int bufferSize)
    {
        var options = new XmlSerializerOptions { DefaultBufferSize = bufferSize };
        foreach (string ns in new[] { "", "urn:検査:🩺", "urn:" + new string('é', 1024), "urn:\uD800" })
        {
            var info = new XmlTypeInfo(typeof(StreamReadItem), "検査", () => new StreamReadItem(), [], ns);
            using var input = new ChunkedReadStream(Encoding.UTF8.GetBytes($"<検査 xmlns='{ns}'/>"), 3);
            Assert.IsType<StreamReadItem>(await S.DeserializeAsync(input, options, info));
            Assert.True(input.CanRead);
            Assert.Equal(input.Length, input.Position);

            using var wrongNs = new ChunkedReadStream(Encoding.UTF8.GetBytes($"<検査 xmlns='{ns}x'/>"), 2);
            await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync(wrongNs, options, info).AsTask());
            using var wrongName = new ChunkedReadStream(Encoding.UTF8.GetBytes($"<検查 xmlns='{ns}'/>"), 1);
            await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync(wrongName, options, info).AsTask());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingDeserializer_spare_releases_transient_metadata_options_and_models(bool malformed)
    {
        var references = await ReadTransientContract(malformed);
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
        Assert.False(references.Model.IsAlive);
        Assert.False(references.Info.IsAlive);
        Assert.False(references.Options.IsAlive);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static async ValueTask<(WeakReference Model, WeakReference Info, WeakReference Options)> ReadTransientContract(bool malformed)
    {
        var model = new StreamReadItem();
        var options = new XmlSerializerOptions();
        var info = new XmlTypeInfo(typeof(StreamReadItem), "Transient", () => model, []);
        using var input = new ChunkedReadStream(
            malformed ? "<Transient><open>"u8.ToArray() : "<Transient/>"u8.ToArray(), 2);
        if (malformed)
            await Assert.ThrowsAsync<XmlProcessingException>(() => S.DeserializeAsync(input, options, info).AsTask());
        else
            Assert.Same(model, await S.DeserializeAsync(input, options, info));
        return (new WeakReference(model), new WeakReference(info), new WeakReference(options));
    }

    [Fact]
    public async Task StreamingDeserializer_cancellation_discards_incomplete_base64_before_next_read()
    {
        var pipe = new Pipe();
        using var cancellation = new CancellationTokenSource();
        await pipe.Writer.WriteAsync("<Array>YWJj<!--x-->ZA"u8.ToArray());
        var interrupted = S.DeserializeAsync<byte[]>(pipe.Reader, cancellationToken: cancellation.Token);
        Assert.False(interrupted.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted.AsTask());
        await pipe.Reader.CompleteAsync();
        await pipe.Writer.CompleteAsync();

        using var fresh = new ChunkedReadStream("<Array>YQ==</Array>"u8.ToArray(), 1);
        Assert.Equal("a"u8.ToArray(), await S.DeserializeAsync<byte[]>(fresh));
    }

    [Fact]
    public async Task StreamingDeserializer_interleaved_reads_keep_independent_builders_after_failure()
    {
        var outer = new Pipe();
        await outer.Writer.WriteAsync("<StreamConcurrentRoot><Tag>first</Tag><Tag>las"u8.ToArray());
        var pending = S.DeserializeAsync<StreamConcurrentRoot>(outer.Reader);
        Assert.False(pending.IsCompleted);

        // Re-enter on the same thread while the first document owns its workspace.
        for (int iteration = 0; iteration < 3; iteration++)
        {
            using var broken = new ChunkedReadStream(
                "<StreamConcurrentRoot xmlns:q='urn:stale'><Tag>abandoned</Tag><Child><Sku>42</Sku>"u8.ToArray(), 7);
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                S.DeserializeAsync<StreamConcurrentRoot>(broken).AsTask());

            using var missing = new ChunkedReadStream("<StreamConcurrentRoot><q:Skip/></StreamConcurrentRoot>"u8.ToArray(), 5);
            await Assert.ThrowsAsync<XmlProcessingException>(() =>
                S.DeserializeAsync<StreamConcurrentRoot>(missing).AsTask());

            using var nested = new ChunkedReadStream(
                "<StreamConcurrentRoot><Tag>nested</Tag></StreamConcurrentRoot>"u8.ToArray(), 4);
            var fresh = await S.DeserializeAsync<StreamConcurrentRoot>(nested);
            Assert.NotNull(fresh);
            Assert.Equal(["nested"], fresh.Tags);
            Assert.Null(fresh.Child);
        }

        await outer.Writer.WriteAsync("t</Tag></StreamConcurrentRoot>"u8.ToArray());
        await outer.Writer.CompleteAsync();
        var result = await pending;
        await outer.Reader.CompleteAsync();
        Assert.NotNull(result);
        Assert.Equal(["first", "last"], result.Tags);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(17)]
    [InlineData(64)]
    [InlineData(1024)]
    public async Task PipeReader_and_Stream_deserialize_complex_graph_across_arbitrary_chunk_sizes(int chunkSize)
    {
        var original = CreateComplexEnvelope(25);
        byte[] wire = S.SerializeToUtf8Bytes(original, StreamingReadContext.Default);

        // PipeReader chunked multi-segment delivery (reflection)
        var pipe = new Pipe();
        Task writeTask = WriteChunkedAsync(pipe.Writer, wire, chunkSize);
        var fromPipe = await S.DeserializeAsync<StreamReadEnvelope>(pipe.Reader);
        await writeTask;
        AssertEnvelopeEqual(original, fromPipe);

        // PipeReader chunked multi-segment delivery (context)
        var pipeCtx = new Pipe();
        Task writeCtx = WriteChunkedAsync(pipeCtx.Writer, wire, chunkSize);
        var fromPipeCtx = await S.DeserializeAsync<StreamReadEnvelope>(pipeCtx.Reader, StreamingReadContext.Default);
        await writeCtx;
        AssertEnvelopeEqual(original, fromPipeCtx);

        // Stream chunked async delivery (generic + untyped)
        await using var chunkedStream = new ChunkedReadStream(wire, chunkSize);
        var fromStream = await S.DeserializeAsync<StreamReadEnvelope>(chunkedStream);
        AssertEnvelopeEqual(original, fromStream);
        Assert.True(chunkedStream.CanRead);
    }

    [Fact]
    public async Task All_six_PipeReader_and_all_six_Stream_overloads_roundtrip_consistently()
    {
        var original = CreateComplexEnvelope(8);
        byte[] wire = S.SerializeToUtf8Bytes(original, StreamingReadContext.Default);
        var options = new XmlSerializerOptions { TypeInfoResolver = StreamingReadContext.Default };
        XmlTypeInfo<StreamReadEnvelope> typedInfo = StreamingReadContext.Default.StreamReadEnvelope;
        XmlTypeInfo untypedInfo = typedInfo;

        // 1-6: PipeReader overloads (including single-segment completed PipeReader fast path!)
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire)));
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(CompletedPipe(wire), typeof(StreamReadEnvelope)));
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), StreamingReadContext.Default));
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(CompletedPipe(wire), typeof(StreamReadEnvelope), StreamingReadContext.Default));
        AssertEnvelopeEqual(original, await S.DeserializeAsync(CompletedPipe(wire), options, typedInfo));
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(CompletedPipe(wire), options, untypedInfo));

        // 7-12: Stream overloads (leaving stream open)
        using var s1 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(s1));
        Assert.True(s1.CanRead);

        using var s2 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(s2, typeof(StreamReadEnvelope)));
        Assert.True(s2.CanRead);

        using var s3 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, await S.DeserializeAsync<StreamReadEnvelope>(s3, StreamingReadContext.Default));
        Assert.True(s3.CanRead);

        using var s4 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(s4, typeof(StreamReadEnvelope), StreamingReadContext.Default));
        Assert.True(s4.CanRead);

        using var s5 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, await S.DeserializeAsync(s5, options, typedInfo));
        Assert.True(s5.CanRead);

        using var s6 = new MemoryStream(wire, false);
        AssertEnvelopeEqual(original, (StreamReadEnvelope?)await S.DeserializeAsync(s6, options, untypedInfo));
        Assert.True(s6.CanRead);
    }

    [Fact]
    public async Task Streaming_deserialize_handles_namespaces_nil_dictionaries_callbacks_and_unmapped_policies()
    {
        const string xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<ns:StreamReadNsRoot xmlns:ns=\"urn:test:ns\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" Code=\"k&amp;1\">" +
            "<ns:Title>Hello <![CDATA[<world>]]> &amp; Ω</ns:Title>" +
            "<ns:Optional xsi:nil=\"true\" />" +
            "<IgnoredExtra><Nested>skip me</Nested></IgnoredExtra>" +
            "<ns:Map><Entry key=\"a\"><Value>10</Value></Entry><Entry key=\"b\"><Value>20</Value></Entry></ns:Map>" +
            "</ns:StreamReadNsRoot>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var pipe = new Pipe();
        Task writer = WriteChunkedAsync(pipe.Writer, bytes, chunkSize: 5);
        var got = await S.DeserializeAsync<StreamReadNsRoot>(pipe.Reader);
        await writer;

        Assert.NotNull(got);
        Assert.Equal("k&1", got.Code);
        Assert.Equal("Hello <world> & Ω", got.Title);
        Assert.Null(got.Optional);
        Assert.Equal(2, got.Map.Count);
        Assert.Equal(10, got.Map["a"]);
        Assert.Equal(20, got.Map["b"]);
        Assert.Equal(["deserializing", "deserialized"], got.Events);

        // UnmappedMemberHandling.Disallow rejects <IgnoredExtra>
        var strictOpts = new XmlSerializerOptions { UnmappedMemberHandling = XmlUnmappedMemberHandling.Disallow };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadNsRoot>(CompletedPipe(bytes), strictOpts).AsTask());
    }

    [Fact]
    public async Task Streaming_deserialize_handles_parameterized_ctor_case_insensitivity_and_populate()
    {
        byte[] recBytes = Encoding.UTF8.GetBytes("<StreamReadRecord><id>99</id><name>Ada</name><extra>hi</extra></StreamReadRecord>");
        var ciOpts = new XmlSerializerOptions { PropertyNameCaseInsensitive = true };
        var rec = await S.DeserializeAsync<StreamReadRecord>(CompletedPipe(recBytes), ciOpts);
        Assert.NotNull(rec);
        Assert.Equal((99, "Ada", "hi"), (rec.Id, rec.Name, rec.Extra));

        byte[] popBytes = Encoding.UTF8.GetBytes("<StreamReadPopulate><Numbers><Item>3</Item><Item>4</Item></Numbers></StreamReadPopulate>");
        var pop = await S.DeserializeAsync<StreamReadPopulate>(CompletedPipe(popBytes));
        Assert.NotNull(pop);
        Assert.Equal([1, 2, 3, 4], pop.Numbers);
    }

    [Theory]
    [InlineData(false, "a", "b")]
    [InlineData(true, "a", "b")]
    [InlineData(false, "é😀", "ascii")]
    [InlineData(true, "é😀", "ascii")]
    [InlineData(false, "abc", "β𐀀")]
    [InlineData(true, "abc", "β𐀀")]
    public async Task Final_buffer_quota_accounts_for_the_previous_read_and_utf16_units(
        bool generated, string first, string last)
    {
        string prefix = $"<StreamReadEnvelope><Label>{first}</Label>";
        string suffix = $"<!--{last}--><Active>true</Active></StreamReadEnvelope>";
        int size = prefix.Length + suffix.Length;
        foreach (long limit in new[] { size - 1, size, long.MaxValue })
        {
            var options = new XmlSerializerOptions { MaxCharactersInDocument = limit };
            var pipe = new Pipe();
            bool completed = false;
            try
            {
                await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("\uFEFF" + prefix));
                var pending = generated
                    ? S.DeserializeAsync<StreamReadEnvelope>(pipe.Reader, new StreamingReadContext(options))
                    : S.DeserializeAsync<StreamReadEnvelope>(pipe.Reader, options);
                Assert.False(pending.IsCompleted);

                // Complete without an earlier flush so the remaining data arrives in the final read.
                pipe.Writer.Write(Encoding.UTF8.GetBytes(suffix));
                await pipe.Writer.CompleteAsync();
                completed = true;
                if (limit < size)
                    await Assert.ThrowsAsync<XmlProcessingException>(() => pending.AsTask());
                else
                {
                    var model = await pending;
                    Assert.Equal(first, model!.Label);
                    Assert.True(model.Active);
                }
            }
            finally
            {
                await pipe.Reader.CompleteAsync();
                if (!completed) await pipe.Writer.CompleteAsync();
            }
        }
    }

    [Fact]
    public async Task Streaming_deserialize_enforces_quotas_validation_and_cancellation()
    {
        byte[] wire = S.SerializeToUtf8Bytes(CreateComplexEnvelope(10), StreamingReadContext.Default);

        // MaxCharactersInDocument enforced (single-chunk AND multi-chunk AND unterminated comment!)
        var smallQuota = new XmlSerializerOptions { MaxCharactersInDocument = 64 };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), smallQuota).AsTask());

        var multiChunkPipe = new Pipe();
        Task multiWriter = WriteChunkedAsync(multiChunkPipe.Writer, wire, chunkSize: 16);
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(multiChunkPipe.Reader, smallQuota).AsTask());
        await multiChunkPipe.Reader.CompleteAsync();
        await multiWriter;

        byte[] hugeComment = Encoding.UTF8.GetBytes("<!--" + new string('a', 512) + "-->");
        var commentPipe = new Pipe();
        Task commentWriter = WriteChunkedAsync(commentPipe.Writer, hugeComment, chunkSize: 32);
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(commentPipe.Reader, smallQuota).AsTask());
        await commentPipe.Reader.CompleteAsync();
        await commentWriter;

        // Single-attribute unbound prefix inside unmapped/skipped element must be rejected
        byte[] unboundSkipped = Encoding.UTF8.GetBytes("<StreamReadItem><Unknown bad:a=\"1\"/><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(unboundSkipped)).AsTask());

        // Scalar.Parse FormatException propagates unwrapped (not wrapped in XmlProcessingException)
        byte[] badScalar = Encoding.UTF8.GetBytes("<StreamReadItem><Sku>not-an-int</Sku><Name>x</Name><Price>1</Price></StreamReadItem>");
        await Assert.ThrowsAsync<FormatException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(badScalar)).AsTask());

        // PipeReader fast-path exception safety: throwing context leaves PipeReader cleanly usable/completable
        var throwingPipe = CompletedPipe(Encoding.UTF8.GetBytes("<StreamReadItem><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem>"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            S.DeserializeAsync<StreamReadItem>(throwingPipe, new ThrowingTryDeserializeContext()).AsTask());
        await throwingPipe.CompleteAsync();

        // MaxDepth enforced
        var shallow = new XmlSerializerOptions { MaxDepth = 2 };
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), shallow).AsTask());

        // XML 1.1 rejected
        byte[] v11 = Encoding.UTF8.GetBytes("<?xml version=\"1.1\"?><StreamReadItem><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(v11)).AsTask());

        // AllowDtd rejected before touching transport
        var dtdOpts = new XmlSerializerOptions { AllowDtd = true };
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(wire), dtdOpts).AsTask());

        // Pre-canceled token rejects before touching transport
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            S.DeserializeAsync<StreamReadEnvelope>(CompletedPipe(wire), cancellationToken: cts.Token).AsTask());

        // Trailing content rejected
        byte[] trailing = Encoding.UTF8.GetBytes("<StreamReadItem><Sku>1</Sku><Name>x</Name><Price>1</Price></StreamReadItem><Extra/>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(trailing)).AsTask());

        // Truncated document rejected
        byte[] truncated = Encoding.UTF8.GetBytes("<StreamReadItem><Sku>1</Sku>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(truncated)).AsTask());

        // UTF-16LE BOM with <?xml version="1.0" encoding="utf-16"?> accepted
        byte[] utf16Valid = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-16\"?><StreamReadItem><Sku>5</Sku><Name>u16</Name><Price>1</Price></StreamReadItem>")];
        var utf16Item = await S.DeserializeAsync<StreamReadItem>(CompletedPipe(utf16Valid));
        Assert.NotNull(utf16Item);
        Assert.Equal((5, "u16"), (utf16Item.Sku, utf16Item.Name));

        // UTF-16LE BOM with mismatched encoding="utf-8" rejected
        byte[] utf16Mismatch = [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?><StreamReadItem><Sku>5</Sku><Name>bad</Name><Price>1</Price></StreamReadItem>")];
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamReadItem>(CompletedPipe(utf16Mismatch)).AsTask());

        // UTF-16LE BOM with lone surrogate rejected strictly (never silently replaced with U+FFFD)
        byte[] utf16BadSurrogate = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<String>"), 0x00, 0xD8, .. Encoding.Unicode.GetBytes("</String>")];
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<string>(CompletedPipe(utf16BadSurrogate)).AsTask());
    }

    [Fact]
    public async Task Streaming_deserialize_handles_polymorphism_xml_text_when_reading_and_nullable_annotations()
    {
        // Root polymorphism with default discriminator namespace
        byte[] defaultPolyXml = S.SerializeToUtf8Bytes<StreamPolyBase>(new StreamPolyDerived { Name = "d1", Extra = 42 });
        var polyDefault = await S.DeserializeAsync<StreamPolyBase>(CompletedPipe(defaultPolyXml));
        var derivedDefault = Assert.IsType<StreamPolyDerived>(polyDefault);
        Assert.Equal(("d1", 42), (derivedDefault.Name, derivedDefault.Extra));

        // Root + nested polymorphism with xsi:type discriminator
        var xsiOpts = new XmlSerializerOptions { UseXsiTypeDiscriminator = true };
        byte[] xsiPolyXml = S.SerializeToUtf8Bytes(new StreamPolyHolder { Item = new StreamPolyDerived { Name = "n1", Extra = 7 } }, xsiOpts);
        var holder = await S.DeserializeAsync<StreamPolyHolder>(CompletedPipe(xsiPolyXml), xsiOpts);
        Assert.NotNull(holder);
        var nestedDerived = Assert.IsType<StreamPolyDerived>(holder.Item);
        Assert.Equal(("n1", 7), (nestedDerived.Name, nestedDerived.Extra));

        // xsi:nil="true" with discriminator rejected
        byte[] nilDisc = Encoding.UTF8.GetBytes(
            "<StreamPolyBase xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:nil=\"true\" xsi:type=\"StreamPolyDerived\" />");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamPolyBase>(CompletedPipe(nilDisc), xsiOpts).AsTask());

        // [XmlText] + [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)] + RespectNullableAnnotations
        byte[] textXml = Encoding.UTF8.GetBytes("<StreamTextModel Kind=\"k1\">body &amp; text</StreamTextModel>");
        var textGot = await S.DeserializeAsync<StreamTextModel>(CompletedPipe(textXml));
        Assert.NotNull(textGot);
        Assert.Equal(("k1", "body & text"), (textGot.Kind, textGot.Body));

        byte[] ignoreReadXml = Encoding.UTF8.GetBytes("<StreamWhenReadingModel><Secret>ignored</Secret><Visible>kept</Visible></StreamWhenReadingModel>");
        var wrGot = await S.DeserializeAsync<StreamWhenReadingModel>(CompletedPipe(ignoreReadXml));
        Assert.NotNull(wrGot);
        Assert.Equal(("initial", "kept"), (wrGot.Secret, wrGot.Visible));

        byte[] nilNonNull = Encoding.UTF8.GetBytes(
            "<StreamWhenReadingModel xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><Visible xsi:nil=\"true\" /></StreamWhenReadingModel>");
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync<StreamWhenReadingModel>(CompletedPipe(nilNonNull), new XmlSerializerOptions { RespectNullableAnnotations = true }).AsTask());
    }

    [Fact]
    public async Task Large_multi_hundred_kilobyte_document_streams_incrementally_over_PipeReader()
    {
        var large = CreateComplexEnvelope(2000);
        byte[] wire = S.SerializeToUtf8Bytes(large, StreamingReadContext.Default);
        Assert.True(wire.Length > 100 * 1024);

        // Use a small Pipe pause threshold (8 KiB) so the writer MUST yield to the reader incrementally!
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 8 * 1024, resumeWriterThreshold: 4 * 1024));
        Task producer = Task.Run(async () =>
        {
            await S.SerializeAsync(pipe.Writer, large, StreamingReadContext.Default);
            await pipe.Writer.CompleteAsync();
        });

        var got = await S.DeserializeAsync<StreamReadEnvelope>(pipe.Reader, StreamingReadContext.Default);
        await producer;
        AssertEnvelopeEqual(large, got);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(64)]
    public async Task StreamingBase64_decodes_element_and_XmlText_across_arbitrary_chunk_boundaries(int chunkSize)
    {
        byte[] payload = new byte[4099]; // non-multiple of 3 to exercise '=' / '==' padding
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((i * 37 + 13) & 0xFF);
        string b64 = Convert.ToBase64String(payload);
        // Insert CRLF + spaces + XML char ref inside Base64 to verify general & escaped paths.
        string wrappedB64 = b64[..20] + "\r\n  " + b64[20..76] + "&#xA;\t" + b64[76..];
        string xml = $"<StreamBinaryHolder><Raw>{wrappedB64}</Raw><Mem>{b64}</Mem><RoMem>{b64}</RoMem><Empty /><TextDoc kind=\"bin\">{wrappedB64}</TextDoc><EmptyNullableText /></StreamBinaryHolder>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var pipe = new Pipe();
        Task writerTask = WriteChunkedAsync(pipe.Writer, bytes, chunkSize);
        var got = await S.DeserializeAsync<StreamBinaryHolder>(pipe.Reader);
        await writerTask;

        Assert.NotNull(got);
        Assert.Equal(payload, got.Raw);
        Assert.Equal(payload, got.Mem.ToArray());
        Assert.Equal(payload, got.RoMem.ToArray());
        Assert.Empty(got.Empty);
        Assert.NotNull(got.TextDoc);
        Assert.Equal("bin", got.TextDoc.Kind);
        Assert.Equal(payload, got.TextDoc.Content);
        Assert.NotNull(got.EmptyNullableText);
        Assert.Null(got.EmptyNullableText.Content);
    }

    [Theory]
    [InlineData("<StreamBinaryHolder><Raw>!!!</Raw></StreamBinaryHolder>", 5)]
    [InlineData("<StreamBinaryHolder><Raw>ABC</Raw></StreamBinaryHolder>", 2)]
    [InlineData("<StreamBinaryHolder><Raw>AA==AAAA</Raw></StreamBinaryHolder>", 4)]
    [InlineData("<StreamBinaryHolder><Raw>AA==  AAAA</Raw></StreamBinaryHolder>", 3)]
    [InlineData("<StreamBinaryHolder><TextDoc>AA==A</TextDoc></StreamBinaryHolder>", 2)]
    public async Task StreamingBase64_rejects_malformed_or_post_padding_data(string xml, int chunkSize)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        var pipe = new Pipe();
        Task writerTask = WriteChunkedAsync(pipe.Writer, bytes, chunkSize);
        await Assert.ThrowsAsync<FormatException>(() =>
            S.DeserializeAsync<StreamBinaryHolder>(pipe.Reader).AsTask());
        await writerTask;
    }

    [Fact]
    public async Task StreamingDeserializer_handles_over_64_properties_SeenOverflow_and_utf8_scalar_attributes()
    {
        // Build an explicit XmlTypeInfo with 70 properties (exceeding 64-bit SeenMask -> exercises SeenOverflow).
        const int propCount = 70;
        var props = new List<XmlPropertyInfo>(propCount);
        for (int i = 0; i < propCount; i++)
        {
            int idx = i;
            props.Add(new XmlPropertyInfo(
                $"P{idx:D2}",
                typeof(int),
                o => ((WideSeenModel)o).Values[idx],
                (o, v) => ((WideSeenModel)o).Values[idx] = (int)v!,
                XmlMemberKind.Element,
                string.Empty,
                isRequired: idx == 68));
        }
        var typeInfo = new XmlTypeInfo(typeof(WideSeenModel), "WideRoot", () => new WideSeenModel(), props);
        var sb = new StringBuilder("<WideRoot>");
        for (int i = 0; i < propCount; i++)
            sb.Append("<P").Append(i.ToString("D2", CultureInfo.InvariantCulture)).Append('>').Append(i + 1).Append("</P").Append(i.ToString("D2", CultureInfo.InvariantCulture)).Append('>');
        sb.Append("</WideRoot>");
        byte[] validBytes = Encoding.UTF8.GetBytes(sb.ToString());

        var pipe = new Pipe();
        Task w1 = WriteChunkedAsync(pipe.Writer, validBytes, chunkSize: 19);
        var wide = (WideSeenModel?)await S.DeserializeAsync(pipe.Reader, new XmlSerializerOptions(), typeInfo);
        await w1;
        Assert.NotNull(wide);
        Assert.Equal(1, wide.Values[0]);
        Assert.Equal(69, wide.Values[68]);
        Assert.Equal(70, wide.Values[69]);

        // Duplicate on property #68 (> 64) must throw XmlProcessingException.
        byte[] dupBytes = Encoding.UTF8.GetBytes("<WideRoot><P68>1</P68><P68>2</P68></WideRoot>");
        var dupPipe = new Pipe();
        Task w2 = WriteChunkedAsync(dupPipe.Writer, dupBytes, chunkSize: 11);
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync(dupPipe.Reader, new XmlSerializerOptions(), typeInfo).AsTask());
        await w2;

        // Missing required property #68 (> 64) must throw XmlProcessingException.
        byte[] missingBytes = Encoding.UTF8.GetBytes("<WideRoot><P00>1</P00></WideRoot>");
        var missPipe = new Pipe();
        Task w3 = WriteChunkedAsync(missPipe.Writer, missingBytes, chunkSize: 11);
        await Assert.ThrowsAsync<XmlProcessingException>(() =>
            S.DeserializeAsync(missPipe.Reader, new XmlSerializerOptions(), typeInfo).AsTask());
        await w3;

        // UTF-8 scalar attributes + case-insensitive non-ASCII fallback (é/É).
        var guid = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        byte[] attrBytes = Encoding.UTF8.GetBytes(
            $"<StreamScalarAttrModel b1=\" 1 \" b2=\"false\" i=\"-42\" l=\"9876543210123\" d=\"123.45\" u=\"42\" ul=\"999\" s=\"-7\" us=\"7\" by=\"255\" sb=\"-128\" g=\"{guid}\"><CAFÉ>ok</CAFÉ></StreamScalarAttrModel>");
        var attrPipe = new Pipe();
        Task w4 = WriteChunkedAsync(attrPipe.Writer, attrBytes, chunkSize: 13);
        var scalarModel = await S.DeserializeAsync<StreamScalarAttrModel>(attrPipe.Reader, new XmlSerializerOptions { PropertyNameCaseInsensitive = true });
        await w4;
        Assert.NotNull(scalarModel);
        Assert.True(scalarModel.B1);
        Assert.False(scalarModel.B2);
        Assert.Equal(-42, scalarModel.I);
        Assert.Equal(9876543210123L, scalarModel.L);
        Assert.Equal(123.45m, scalarModel.D);
        Assert.Equal(42u, scalarModel.U);
        Assert.Equal(999ul, scalarModel.Ul);
        Assert.Equal((short)-7, scalarModel.S);
        Assert.Equal((ushort)7, scalarModel.Us);
        Assert.Equal((byte)255, scalarModel.By);
        Assert.Equal((sbyte)-128, scalarModel.Sb);
        Assert.Equal(guid, scalarModel.G);
        Assert.Equal("ok", scalarModel.Cafe);
    }

    [Fact]
    public async Task StreamingDeserializer_xsi_nil_binds_null_for_object_interface_and_collections()
    {
        const string xml =
            "<StreamNilPolymorphicHolder xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">" +
            "<Any xsi:nil=\"true\"/>" +
            "<Handle xsi:nil=\"true\"/>" +
            "<UnwrappedAny xsi:nil=\"true\"/>" +
            "<Items><Item xsi:nil=\"true\"/></Items>" +
            "<Map><Entry key=\"k\"><Value xsi:nil=\"true\"/></Entry></Map>" +
            "</StreamNilPolymorphicHolder>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var pipe = new Pipe();
        Task w = WriteChunkedAsync(pipe.Writer, bytes, chunkSize: 17);
        var got = await S.DeserializeAsync<StreamNilPolymorphicHolder>(pipe.Reader);
        await w;

        Assert.NotNull(got);
        Assert.Null(got.Any);
        Assert.Null(got.Handle);
        Assert.NotNull(got.UnwrappedAny);
        Assert.Single(got.UnwrappedAny);
        Assert.Null(got.UnwrappedAny[0]);
        Assert.NotNull(got.Items);
        Assert.Single(got.Items);
        Assert.Null(got.Items[0]);
        Assert.NotNull(got.Map);
        Assert.True(got.Map.ContainsKey("k"));
        Assert.Null(got.Map["k"]);
    }

    [Fact]
    public async Task StreamingDeserializer_concurrent_deserialization_on_shared_options_is_thread_safe()
    {
        var sharedOptions = new XmlSerializerOptions();
        const string xml =
            "<StreamConcurrentRoot>" +
            "<CustomList><EntryItem>10</EntryItem><EntryItem>20</EntryItem></CustomList>" +
            "<Tag>alpha</Tag><Tag>beta</Tag>" +
            "<Child><Sku>7</Sku><Name>Widget</Name><Price>2.5</Price></Child>" +
            "</StreamConcurrentRoot>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        Task[] tasks = new Task[8];
        for (int t = 0; t < tasks.Length; t++)
        {
            tasks[t] = Task.Run(async () =>
            {
                for (int iter = 0; iter < 25; iter++)
                {
                    var pipe = new Pipe();
                    Task w = WriteChunkedAsync(pipe.Writer, bytes, chunkSize: 19);
                    var got = await S.DeserializeAsync<StreamConcurrentRoot>(pipe.Reader, sharedOptions);
                    await w;
                    Assert.NotNull(got);
                    Assert.Equal([10, 20], got.CustomList);
                    Assert.Equal(["alpha", "beta"], got.Tags);
                    Assert.NotNull(got.Child);
                    Assert.Equal("Widget", got.Child.Name);
                }
            });
        }
        await Task.WhenAll(tasks);
    }

    private static PipeReader CompletedPipe(byte[] bytes)
    {
        var pipe = new Pipe();
        pipe.Writer.Write(bytes);
        pipe.Writer.Complete();
        return pipe.Reader;
    }

    private static async Task WriteChunkedAsync(PipeWriter writer, byte[] bytes, int chunkSize)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            int take = Math.Min(chunkSize, bytes.Length - offset);
            Memory<byte> mem = writer.GetMemory(take);
            bytes.AsSpan(offset, take).CopyTo(mem.Span);
            writer.Advance(take);
            offset += take;
            await writer.FlushAsync();
        }
        await writer.CompleteAsync();
    }

    private static StreamReadEnvelope CreateComplexEnvelope(int itemCount)
    {
        var items = new List<StreamReadItem>(itemCount);
        for (int i = 0; i < itemCount; i++)
        {
            items.Add(new StreamReadItem
            {
                Sku = i + 1,
                Name = string.Create(CultureInfo.InvariantCulture, $"Item-{i}&Ω"),
                Price = 1.5 + i
            });
        }
        return new StreamReadEnvelope
        {
            Id = 77,
            Label = "Batch & Co",
            Active = true,
            Tags = ["alpha", "beta"],
            Items = items
        };
    }

    private static void AssertEnvelopeEqual(StreamReadEnvelope expected, StreamReadEnvelope? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Label, actual.Label);
        Assert.Equal(expected.Active, actual.Active);
        Assert.Equal(expected.Tags, actual.Tags);
        Assert.Equal(expected.Items.Count, actual.Items.Count);
        for (int i = 0; i < expected.Items.Count; i++)
        {
            Assert.Equal(expected.Items[i].Sku, actual.Items[i].Sku);
            Assert.Equal(expected.Items[i].Name, actual.Items[i].Name);
            Assert.Equal(expected.Items[i].Price, actual.Items[i].Price);
        }
    }

    private sealed class ChunkedReadStream(byte[] data, int maxChunk) : MemoryStream(data, writable: false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int take = Math.Min(buffer.Length, maxChunk);
            return base.ReadAsync(buffer[..take], cancellationToken);
        }
    }
}

public sealed class StreamReadItem
{
    public int Sku { get; set; }
    public string Name { get; set; } = "";
    public double Price { get; set; }
}

public sealed class StreamReadEnvelope
{
    [XmlAttribute("id")]
    public int Id { get; set; }
    public string Label { get; set; } = "";
    public bool Active { get; set; }
    public string[] Tags { get; set; } = [];
    public List<StreamReadItem> Items { get; set; } = [];
}

[XmlRoot("StreamReadNsRoot", Namespace = "urn:test:ns")]
public sealed class StreamReadNsRoot : IXmlOnDeserializing, IXmlOnDeserialized
{
    [XmlAttribute("Code")]
    public string Code { get; set; } = "";
    [XmlElement("Title", Namespace = "urn:test:ns")]
    public string Title { get; set; } = "";
    [XmlElement("Optional", Namespace = "urn:test:ns")]
    public string? Optional { get; set; } = "default";
    [XmlElement("Map", Namespace = "urn:test:ns")]
    public Dictionary<string, int> Map { get; set; } = new(StringComparer.Ordinal);
    [XmlIgnore]
    public List<string> Events { get; } = [];

    public void OnDeserializing() => Events.Add("deserializing");
    public void OnDeserialized() => Events.Add("deserialized");
}

public sealed class StreamReadRecord
{
    public StreamReadRecord(int id, string name)
    {
        Id = id;
        Name = name;
    }

    public int Id { get; }
    public string Name { get; }
    public string? Extra { get; set; }
}

public sealed class StreamReadPopulate
{
    [XmlObjectCreationHandling(XmlObjectCreationHandling.Populate)]
    public List<int> Numbers { get; } = [1, 2];
}

[XmlSerializable(typeof(StreamReadEnvelope))]
[XmlSerializable(typeof(StreamReadItem))]
public partial class StreamingReadContext : XmlSerializerContext;

[XmlInclude(typeof(StreamPolyDerived))]
public abstract class StreamPolyBase
{
    public string Name { get; set; } = "";
}

public sealed class StreamPolyDerived : StreamPolyBase
{
    public int Extra { get; set; }
}

public sealed class StreamPolyHolder
{
    public StreamPolyBase? Item { get; set; }
}

public sealed class StreamTextModel
{
    [XmlAttribute("Kind")]
    public string Kind { get; set; } = "";
    [XmlText]
    public string Body { get; set; } = "";
}

public sealed class StreamWhenReadingModel
{
    [XmlIgnore(Condition = XmlIgnoreCondition.WhenReading)]
    public string Secret { get; set; } = "initial";
    public string Visible { get; set; } = "";
}

public sealed class StreamBinaryTextDoc
{
    [XmlAttribute("kind")]
    public string Kind { get; set; } = "";
    [XmlText]
    public byte[] Content { get; set; } = [];
}

public sealed class StreamNullableBinaryTextDoc
{
    [XmlText]
    public ReadOnlyMemory<byte>? Content { get; set; }
}

public sealed class StreamBinaryHolder
{
    public byte[] Raw { get; set; } = [];
    public Memory<byte> Mem { get; set; }
    public ReadOnlyMemory<byte> RoMem { get; set; }
    public byte[] Empty { get; set; } = [1];
    public StreamBinaryTextDoc? TextDoc { get; set; }
    public StreamNullableBinaryTextDoc? EmptyNullableText { get; set; }
}

public sealed class StreamScalarAttrModel
{
    [XmlAttribute("b1")] public bool B1 { get; set; }
    [XmlAttribute("b2")] public bool B2 { get; set; } = true;
    [XmlAttribute("i")] public int I { get; set; }
    [XmlAttribute("l")] public long L { get; set; }
    [XmlAttribute("d")] public decimal D { get; set; }
    [XmlAttribute("u")] public uint U { get; set; }
    [XmlAttribute("ul")] public ulong Ul { get; set; }
    [XmlAttribute("s")] public short S { get; set; }
    [XmlAttribute("us")] public ushort Us { get; set; }
    [XmlAttribute("by")] public byte By { get; set; }
    [XmlAttribute("sb")] public sbyte Sb { get; set; }
    [XmlAttribute("g")] public Guid G { get; set; }
    [XmlElement("café")] public string Cafe { get; set; } = "";
}

public sealed class WideSeenModel
{
    public int[] Values { get; } = new int[70];
}

public sealed class StreamNilPolymorphicHolder
{
    public object? Any { get; set; } = new object();
    public IDisposable? Handle { get; set; }
    [XmlElement("UnwrappedAny", IsUnwrapped = true)]
    public List<object?>? UnwrappedAny { get; set; }
    public List<object?>? Items { get; set; }
    public Dictionary<string, object?>? Map { get; set; }
}

public sealed class StreamConcurrentRoot
{
    [XmlArrayItem("EntryItem")]
    public List<int> CustomList { get; set; } = [];
    [XmlElement("Tag", IsUnwrapped = true)]
    public List<string> Tags { get; set; } = [];
    public StreamReadItem? Child { get; set; }
}

internal sealed class ThrowingTryDeserializeContext : XmlSerializerContext
{
    public override XmlTypeInfo? GetTypeInfo(Type type) => StreamingReadContext.Default.GetTypeInfo(type);
    public override bool TryDeserialize(Type type, ReadOnlySpan<byte> xml, out object? value) =>
        throw new InvalidOperationException("Simulated fast-path throw.");
}
